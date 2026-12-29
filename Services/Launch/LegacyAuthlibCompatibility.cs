using System;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using ZenithLauncher.Models;

namespace ZenithLauncher.Services.Launch;

// Authlib 2.1.28 incorrectly disables multiplayer in offline profiles on 1.16.4/5.
// Use Mojang's compatible library for this process only, leaving installed versions intact.
internal static class LegacyAuthlibCompatibility
{
    // com.mojang:authlib:2.2.30 from Mojang's 1.17-rc1 library manifest.
    private const string Url = "https://libraries.minecraft.net/com/mojang/authlib/2.2.30/authlib-2.2.30.jar";
    private const string Sha1 = "d6e677199aa6b19c4a9a2e725034149eb3e746f8";
    private const int Size = 87497;
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly Regex ClassPath = new(
        @"(?<!\S)(?:-cp|-classpath|--class-path)\s+(?:""(?<cp>[^""]*)""|(?<cp>\S+))",
        RegexOptions.CultureInvariant);

    internal static string Rewrite(string arguments, string libraryRoot, string version, AccountType account)
    {
        if (account != AccountType.Offline || version is not ("1.16.4" or "1.16.5"))
            return arguments;

        var group = ClassPath.Match(arguments).Groups["cp"];
        if (!group.Success) return arguments;
        var entries = group.Value.Split(';');
        var original = Path.Combine(libraryRoot, "com", "mojang", "authlib", "2.1.28", "authlib-2.1.28.jar");
        var index = Array.FindIndex(entries, path => path.Equals(original, StringComparison.OrdinalIgnoreCase));
        if (index < 0) return arguments;
        entries[index] = Target(libraryRoot);
        return arguments[..group.Index] + string.Join(';', entries) + arguments[(group.Index + group.Length)..];
    }

    private static string Target(string root) =>
        Path.Combine(root, "com", "mojang", "authlib", "2.2.30", "authlib-2.2.30.jar");

    internal static async Task<string> PrepareAsync(string arguments, string libraryRoot, string version,
        AccountType account, CancellationToken ct, HttpClient? http = null)
    {
        ct.ThrowIfCancellationRequested();
        var updated = Rewrite(arguments, libraryRoot, version, account);
        if (updated == arguments) return arguments;
        var target = Target(libraryRoot);
        await Gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (new FileInfo(target) is { Exists: true, Length: Size } &&
                ModLoaderInstaller.VerifyFileDigest(target, Sha1, "SHA1"))
                return updated;

            if (Preparation.Current?.Offline == true) return arguments;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            var token = timeout.Token;
            using var response = await NetworkUrlSafety.SendWithHttpsRedirectsAsync(
                http ?? LaunchService.SharedHttp, new Uri(Url), false, NetworkUrlSafety.DefaultMaxRedirects,
                HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            await using var input = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            var bytes = new byte[Size];
            await input.ReadExactlyAsync(bytes, token).ConfigureAwait(false);
            if (await input.ReadAsync(new byte[1], token).ConfigureAwait(false) != 0 ||
                Convert.ToHexStringLower(SHA1.HashData(bytes)) != Sha1)
                throw new InvalidDataException("Authlib 2.2.30 failed Mojang manifest validation.");

            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            var stage = $"{target}.{Guid.NewGuid():N}.tmp";
            try
            {
                await File.WriteAllBytesAsync(stage, bytes, token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                File.Move(stage, target, overwrite: true);
            }
            finally
            {
                File.Delete(stage);
            }
            return updated;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException
            or HttpRequestException or OperationCanceledException)
        {
            ct.ThrowIfCancellationRequested();
            LauncherLog.Warn($"Authlib compatibility update unavailable, keeping original library: {ex.Message}");
            return arguments;
        }
        finally
        {
            Gate.Release();
        }
    }
}

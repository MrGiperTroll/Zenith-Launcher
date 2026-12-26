using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ZenithLauncher.PluginApi;

namespace ZenithLauncher.Services.Plugins;

/// <summary>
/// Builds capability-enforcing scoped adapters for <see cref="IPluginCatalogService"/>,
/// <see cref="IPluginJavaService"/>, and <see cref="IPluginModAuditService"/>.
/// </summary>
internal sealed class PluginHostCatalogOperations
{
    private readonly PluginHostInstanceOperations _instanceOps;
    private readonly CatalogModResolverService _catalogResolver;
    private readonly JavaInventoryService _javaInventory;
    private readonly Action<string>? _onInstanceMutated;

    public PluginHostCatalogOperations(
        PluginHostInstanceOperations instanceOps,
        CatalogModResolverService catalogResolver,
        JavaInventoryService javaInventory,
        Action<string>? onInstanceMutated = null)
    {
        _instanceOps = instanceOps ?? throw new ArgumentNullException(nameof(instanceOps));
        _catalogResolver = catalogResolver ?? throw new ArgumentNullException(nameof(catalogResolver));
        _javaInventory = javaInventory ?? throw new ArgumentNullException(nameof(javaInventory));
        _onInstanceMutated = onInstanceMutated;
    }

    public IPluginCatalogService CreateScopedCatalogService(
        Action<string, string, string> ensurePermission,
        bool isFullTrust,
        Action<string, string>? validateModFilePath = null)
        => new ScopedPluginCatalogService(_instanceOps, _catalogResolver, _onInstanceMutated, ensurePermission, isFullTrust, validateModFilePath);

    public IPluginJavaService CreateScopedJavaService(
        Action<string, string, string> ensurePermission,
        bool isFullTrust)
        => new ScopedPluginJavaService(_javaInventory, ensurePermission, isFullTrust);

    public IPluginModAuditService CreateScopedModAuditService(
        Action<string, string, string> ensurePermission,
        bool isFullTrust)
        => new ScopedPluginModAuditService(_instanceOps, ensurePermission, isFullTrust);

    private sealed class ScopedPluginCatalogService : IPluginCatalogService
    {
        private readonly PluginHostInstanceOperations _instanceOps;
        private readonly CatalogModResolverService _resolver;
        private readonly Action<string>? _onInstanceMutated;
        private readonly Action<string, string, string> _ensurePermission;
        private readonly bool _isFullTrust;
        private readonly Action<string, string>? _validateModFilePath;

        public ScopedPluginCatalogService(
            PluginHostInstanceOperations instanceOps,
            CatalogModResolverService resolver,
            Action<string>? onInstanceMutated,
            Action<string, string, string> ensurePermission,
            bool isFullTrust,
            Action<string, string>? validateModFilePath = null)
        {
            _instanceOps = instanceOps;
            _resolver = resolver;
            _onInstanceMutated = onInstanceMutated;
            _ensurePermission = ensurePermission;
            _isFullTrust = isFullTrust;
            _validateModFilePath = validateModFilePath;
        }

        public Task<PluginCatalogIdentifyResult> IdentifyModAsync(string filePath, CancellationToken ct = default)
        {
            if (!_isFullTrust)
            {
                _ensurePermission(PluginPermissions.Network, "catalog.identifyMod", filePath ?? string.Empty);
                _ensurePermission(PluginPermissions.FsInstances, "catalog.identifyMod", filePath ?? string.Empty);
                _validateModFilePath?.Invoke(filePath ?? string.Empty, "catalog.identifyMod");
            }
            return _resolver.IdentifyModFileAsync(filePath ?? string.Empty, ct);
        }

        public Task<IReadOnlyDictionary<string, PluginCatalogIdentifyResult>> IdentifyModsAsync(
            IReadOnlyList<string> filePaths,
            CancellationToken ct = default)
        {
            var safePaths = filePaths ?? Array.Empty<string>();
            if (!_isFullTrust)
            {
                _ensurePermission(PluginPermissions.Network, "catalog.identifyMods", $"{safePaths.Count} file(s)");
                _ensurePermission(PluginPermissions.FsInstances, "catalog.identifyMods", $"{safePaths.Count} file(s)");
                foreach (var fp in safePaths)
                    _validateModFilePath?.Invoke(fp ?? string.Empty, "catalog.identifyMods");
            }
            return _resolver.IdentifyModFilesAsync(safePaths, ct);
        }

        public Task<PluginCatalogVersionInfo?> FindCompatibleVersionAsync(
            PluginCatalogFindRequest request,
            CancellationToken ct = default)
        {
            if (!_isFullTrust)
            {
                _ensurePermission(PluginPermissions.Network, "catalog.findCompatibleVersion", request?.ProjectId ?? request?.ModId ?? request?.Query ?? string.Empty);
                if (!string.IsNullOrWhiteSpace(request?.RequesterFilePath))
                {
                    _ensurePermission(PluginPermissions.FsInstances, "catalog.findCompatibleVersion", request.RequesterFilePath);
                    _validateModFilePath?.Invoke(request.RequesterFilePath, "catalog.findCompatibleVersion");
                }
            }
            return _resolver.FindCompatibleVersionAsync(request ?? new PluginCatalogFindRequest(), ct);
        }

        public Task<PluginCatalogInstallResult> InstallModAsync(
            PluginCatalogInstallRequest request,
            IProgress<double>? progress = null,
            CancellationToken ct = default)
        {
            ArgumentNullException.ThrowIfNull(request);
            if (!_isFullTrust)
            {
                _ensurePermission(PluginPermissions.Network, "catalog.installMod", request.InstanceId);
                _ensurePermission(PluginPermissions.FsInstances, "catalog.installMod", $"{request.InstanceId}:{request.FileName ?? request.Version?.FileName ?? ""}");
            }

            var downloadUrl = !string.IsNullOrWhiteSpace(request.DownloadUrl)
                ? request.DownloadUrl.Trim()
                : request.Version?.DownloadUrl?.Trim();
            if (!string.IsNullOrWhiteSpace(downloadUrl) &&
                !NetworkUrlSafety.IsSafePublicHttpOrHttpsUrl(downloadUrl, out _, allowLoopback: PluginHostHttpOperations.AllowLoopbackForTests))
            {
                return Task.FromResult(new PluginCatalogInstallResult
                {
                    Success = false,
                    InstanceId = request.InstanceId,
                    Error = "Invalid or unsafe mod download URL."
                });
            }

            var instance = _instanceOps.FindInstanceModel(request.InstanceId);
            if (instance == null)
            {
                return Task.FromResult(new PluginCatalogInstallResult
                {
                    Success = false,
                    InstanceId = request.InstanceId,
                    Error = $"Instance '{request.InstanceId}' not found."
                });
            }

            return _resolver.InstallResolvedModAsync(instance, request, progress, _onInstanceMutated, requireHash: !_isFullTrust, ct);
        }

        public Task<PluginCatalogInstallResult> FindAndInstallCompatibleModAsync(
            string instanceId,
            PluginCatalogFindRequest request,
            string? replaceFileName = null,
            IProgress<double>? progress = null,
            CancellationToken ct = default)
        {
            ArgumentNullException.ThrowIfNull(request);
            if (!_isFullTrust)
            {
                _ensurePermission(PluginPermissions.Network, "catalog.findAndInstallCompatibleMod", request.ProjectId ?? request.ModId ?? request.Query ?? string.Empty);
                _ensurePermission(PluginPermissions.FsInstances, "catalog.findAndInstallCompatibleMod", instanceId ?? string.Empty);
                if (!string.IsNullOrWhiteSpace(request.RequesterFilePath))
                    _validateModFilePath?.Invoke(request.RequesterFilePath, "catalog.findAndInstallCompatibleMod");
            }

            var instance = _instanceOps.FindInstanceModel(instanceId);
            if (instance == null)
            {
                return Task.FromResult(new PluginCatalogInstallResult
                {
                    Success = false,
                    InstanceId = instanceId ?? string.Empty,
                    Error = $"Instance '{instanceId}' not found."
                });
            }

            return _resolver.FindAndInstallCompatibleModAsync(instance, request, replaceFileName, progress, _onInstanceMutated, requireHash: !_isFullTrust, ct);
        }
    }

    private sealed class ScopedPluginJavaService : IPluginJavaService
    {
        private readonly JavaInventoryService _java;
        private readonly Action<string, string, string> _ensurePermission;
        private readonly bool _isFullTrust;

        public ScopedPluginJavaService(
            JavaInventoryService java,
            Action<string, string, string> ensurePermission,
            bool isFullTrust)
        {
            _java = java;
            _ensurePermission = ensurePermission;
            _isFullTrust = isFullTrust;
        }

        public int GetRecommendedMajor(string? gameVersion) => _java.GetRecommendedMajor(gameVersion);

        public Task<IReadOnlyList<PluginJavaInstallation>> ListInstalledAsync(CancellationToken ct = default)
            => _java.ListInstalledAsync(ct);

        public Task<PluginJavaDownloadResult> DownloadAdoptiumAsync(
            int majorVersion,
            IProgress<double>? progress = null,
            CancellationToken ct = default)
        {
            if (!_isFullTrust)
                _ensurePermission(PluginPermissions.Network, "java.downloadAdoptium", $"Java {majorVersion}");
            return _java.DownloadAdoptiumAsync(majorVersion, progress, ct);
        }
    }

    private sealed class ScopedPluginModAuditService : IPluginModAuditService
    {
        private readonly PluginHostInstanceOperations _instanceOps;
        private readonly Action<string, string, string> _ensurePermission;
        private readonly bool _isFullTrust;

        public ScopedPluginModAuditService(
            PluginHostInstanceOperations instanceOps,
            Action<string, string, string> ensurePermission,
            bool isFullTrust)
        {
            _instanceOps = instanceOps;
            _ensurePermission = ensurePermission;
            _isFullTrust = isFullTrust;
        }

        public PluginModCompatibilityReport? AnalyzeInstance(string instanceId)
        {
            if (!_isFullTrust)
                _ensurePermission(PluginPermissions.FsInstances, "instances.auditMods", instanceId ?? string.Empty);

            var inst = _instanceOps.FindInstanceModel(instanceId);
            if (inst == null)
                return null;

            var report = ModCompatibilityAuditService.AnalyzeInstance(inst);
            return new PluginModCompatibilityReport
            {
                InstanceId = inst.Id,
                InstanceGameVersion = report.InstanceGameVersion,
                InstanceLoader = report.InstanceLoader,
                TotalEnabledMods = report.TotalEnabledMods,
                CompatibleModsCount = report.CompatibleModsCount,
                IncompatibleModsCount = report.IncompatibleModsCount,
                UnknownModsCount = report.UnknownModsCount,
                DominantLoader = report.DominantLoader,
                DominantLoaderShare = report.DominantLoaderShare,
                DominantMinecraftVersion = report.DominantMinecraftVersion,
                DominantVersionShare = report.DominantVersionShare,
                IsWholeModpackMismatch = report.IsWholeModpackMismatch,
                Issues = report.Issues.Select(i => new PluginModCompatibilityIssue
                {
                    FileName = i.FileName,
                    ConflictingFileName = i.ConflictingFileName,
                    ModId = i.ModId,
                    ModName = i.ModName,
                    InstalledVersion = i.InstalledVersion,
                    Kind = i.Kind.ToString(),
                    Reason = i.Reason,
                    DetectedLoaders = i.DetectedLoaders,
                    ExpectedMinecraftRanges = i.ExpectedMinecraftRanges,
                    RequiredModId = i.RequiredModId,
                    RequiredVersionRange = i.RequiredVersionRange
                }).ToList()
            };
        }
    }
}

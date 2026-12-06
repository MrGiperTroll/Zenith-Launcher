using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using Acornima;
using Acornima.Ast;
using ZenithLauncher.PluginApi;

namespace ZenithLauncher.Services.Plugins.Js;

/// <summary>
/// Passive Acornima AST parser extracting plugin manifest and settings schema without executing untrusted JS.
/// </summary>
internal static class JsAstMetadataExtractor
{
    public static readonly Regex ExportKeywordRegex = new(@"(^|\s)(export|import)\b", RegexOptions.Compiled);

    public static PluginMetadataProbeResult Extract(
        string source,
        string fullPath,
        string fileName,
        string fallbackId,
        string fallbackName,
        string fileHash)
    {
        Acornima.Ast.Program program;
        try
        {
            var parser = new Parser();
            try
            {
                program = parser.ParseModule(source);
            }
            catch (ParseErrorException) when (!ExportKeywordRegex.IsMatch(source))
            {
                program = new Parser().ParseScript(source);
            }
        }
        catch (Exception ex)
        {
            return new PluginMetadataProbeResult
            {
                Manifest = new PluginManifest
                {
                    Id = fallbackId,
                    Name = fallbackName,
                    FileName = fileName,
                    SourcePath = fullPath,
                    FileHash = fileHash,
                    RuntimeKind = PluginRuntimeKind.Js
                },
                ParseError = ex.Message
            };
        }

        var id = fallbackId;
        var name = fallbackName;
        var version = "1.0.0";
        var author = string.Empty;
        var description = string.Empty;
        var permissions = new List<string>();
        var settings = new List<PluginSettingSchema>();

        foreach (var stmt in program.Body)
        {
            VariableDeclaration? varDecl = stmt switch
            {
                ExportNamedDeclaration { Declaration: VariableDeclaration vd } => vd,
                VariableDeclaration vd => vd,
                _ => null
            };

            if (varDecl != null)
            {
                foreach (var declarator in varDecl.Declarations)
                {
                    if (declarator.Id is not Identifier ident)
                        continue;

                    if (ident.Name == "manifest" && declarator.Init is ObjectExpression objExpr)
                    {
                        ExtractManifestFromAst(objExpr, ref id, ref name, ref version, ref author, ref description, permissions);
                    }
                    else if (ident.Name == "settings" && declarator.Init is ArrayExpression arrExpr)
                    {
                        ExtractSettingsFromAst(arrExpr, settings);
                    }
                }
            }
            else if (stmt is ExportDefaultDeclaration { Declaration: ObjectExpression defObj })
            {
                foreach (var node in defObj.Properties)
                {
                    if (node is not ObjectProperty prop)
                        continue;
                    var key = GetPropertyKeyName(prop.Key);
                    if (key == "manifest" && prop.Value is ObjectExpression manifestObj)
                        ExtractManifestFromAst(manifestObj, ref id, ref name, ref version, ref author, ref description, permissions);
                    else if (key == "settings" && prop.Value is ArrayExpression settingsArr)
                        ExtractSettingsFromAst(settingsArr, settings);
                }
            }
        }

        return new PluginMetadataProbeResult
        {
            Manifest = new PluginManifest
            {
                Id = string.IsNullOrWhiteSpace(id) ? fallbackId : id,
                Name = string.IsNullOrWhiteSpace(name) ? fallbackName : name,
                Version = string.IsNullOrWhiteSpace(version) ? "1.0.0" : version,
                Author = author,
                Description = description,
                Permissions = PluginPermissions.Normalize(permissions),
                RuntimeKind = PluginRuntimeKind.Js,
                SourcePath = fullPath,
                FileName = fileName,
                FileHash = fileHash
            },
            SettingsSchema = settings
        };
    }

    public static PluginSettingKind ParseSettingKind(string? raw) => (raw ?? string.Empty).Trim().ToLowerInvariant() switch
    {
        "bool" or "boolean" or "toggle" => PluginSettingKind.Bool,
        "number" or "int" or "float" => PluginSettingKind.Number,
        "select" or "enum" or "dropdown" => PluginSettingKind.Select,
        "button" or "action" => PluginSettingKind.Button,
        _ => PluginSettingKind.String
    };

    private static void ExtractManifestFromAst(
        ObjectExpression obj,
        ref string id,
        ref string name,
        ref string version,
        ref string author,
        ref string description,
        List<string> permissions)
    {
        foreach (var node in obj.Properties)
        {
            if (node is not ObjectProperty prop)
                continue;
            var key = GetPropertyKeyName(prop.Key);
            if (key == null)
                continue;

            if (key == "permissions" && prop.Value is ArrayExpression permsArr)
            {
                foreach (var item in permsArr.Elements)
                {
                    var perm = TryGetAstString(item);
                    if (!string.IsNullOrWhiteSpace(perm))
                        permissions.Add(perm);
                }
                continue;
            }

            var str = TryGetAstString(prop.Value);
            if (str == null)
                continue;

            switch (key)
            {
                case "id": id = str; break;
                case "name": name = str; break;
                case "version": version = str; break;
                case "author": author = str; break;
                case "description": description = str; break;
            }
        }
    }

    private static void ExtractSettingsFromAst(ArrayExpression arr, List<PluginSettingSchema> target)
    {
        foreach (var el in arr.Elements)
        {
            if (el is not ObjectExpression obj)
                continue;

            string key = string.Empty;
            string typeStr = "string";
            string title = string.Empty;
            string? description = null;
            object? defaultValue = null;
            double? min = null;
            double? max = null;
            double? step = null;
            string? buttonText = null;
            var options = new List<string>();

            foreach (var propNode in obj.Properties)
            {
                if (propNode is not ObjectProperty prop)
                    continue;

                var propKey = GetPropertyKeyName(prop.Key);
                switch (propKey)
                {
                    case "key": key = TryGetAstString(prop.Value) ?? string.Empty; break;
                    case "type": typeStr = TryGetAstString(prop.Value) ?? "string"; break;
                    case "title": title = TryGetAstString(prop.Value) ?? string.Empty; break;
                    case "description": description = TryGetAstString(prop.Value); break;
                    case "buttonText": buttonText = TryGetAstString(prop.Value); break;
                    case "defaultValue":
                    case "default":
                        defaultValue = TryGetAstLiteralObject(prop.Value);
                        break;
                    case "min": min = TryGetAstNumber(prop.Value); break;
                    case "max": max = TryGetAstNumber(prop.Value); break;
                    case "step": step = TryGetAstNumber(prop.Value); break;
                    case "options":
                        if (prop.Value is ArrayExpression optArr)
                        {
                            foreach (var optEl in optArr.Elements)
                            {
                                var s = TryGetAstString(optEl);
                                if (!string.IsNullOrEmpty(s))
                                    options.Add(s);
                            }
                        }
                        break;
                }
            }

            if (string.IsNullOrWhiteSpace(key))
                continue;

            target.Add(new PluginSettingSchema
            {
                Key = key,
                Kind = ParseSettingKind(typeStr),
                Title = string.IsNullOrWhiteSpace(title) ? key : title,
                Description = description,
                DefaultValue = defaultValue,
                Min = min,
                Max = max,
                Step = step,
                Options = options,
                ButtonText = buttonText
            });
        }
    }

    private static string? GetPropertyKeyName(Expression key) => key switch
    {
        Identifier ident => ident.Name,
        StringLiteral lit => lit.Value,
        _ => null
    };

    private static string? TryGetAstString(Node? node) => node switch
    {
        StringLiteral s => s.Value,
        _ => null
    };

    private static double? TryGetAstNumber(Node? node) => node switch
    {
        NumericLiteral n => n.Value,
        UnaryExpression { Operator: Operator.UnaryNegation, Argument: NumericLiteral n } => -n.Value,
        _ => null
    };

    private static object? TryGetAstLiteralObject(Node? node) => node switch
    {
        BooleanLiteral b => b.Value,
        StringLiteral s => s.Value,
        NumericLiteral n => n.Value,
        UnaryExpression { Operator: Operator.UnaryNegation, Argument: NumericLiteral n } => -n.Value,
        _ => null
    };
}

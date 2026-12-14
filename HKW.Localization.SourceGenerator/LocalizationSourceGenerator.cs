using System.Collections.Immutable;
using System.Text;
using HKW.SourceGeneratorUtils;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;

namespace HKW.Localization.SourceGenerator;

/// <summary>
/// HKW.Localization Roslyn 增量源生成器:
/// 从主语言 JSON 自动生成强类型 Key 枚举, 强类型代理类 (含中文/默认原文 XML 摘要注释与精确参数个数 Format_* 方法)
/// 并在编译期同步校验同目录附属语言文件的占位符一致性, 缺键与孤儿键
/// </summary>
[Generator(LanguageNames.CSharp)]
public sealed class LocalizationSourceGenerator : IIncrementalGenerator
{
    private const string LocalizationClassAttributeFullName =
        "HKW.Localization.LocalizationClassAttribute";

    private static readonly HashSet<string> ReservedMemberNames = new(StringComparer.Ordinal)
    {
        "ScopeName",
        "Instance",
        "Scope",
        "BoundScope",
        "PropertyChanged",
        "Create",
        "Dispose",
        "RaiseAllChanged",
        "RegisterKeyMapping",
        "GetKeyName",
        "GetFallback",
        "Get",
        "Format",
        "GetText",
        "FormatText",
        "Observe",
        "ObserveFormat",
        "ObserveText",
        "ObserveFormatText",
        "_allPropertiesChangedEventArgs",
        "_scope",
        "_canDispose",
        "_cultureChangedHandler",
        "Equals",
        "GetHashCode",
        "GetType",
        "ToString",
        "Finalize",
        "MemberwiseClone",
    };

    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        // 1. 收集所有标记了 [LocalizationClass] 的类声明 (全值相等模型以保证增量缓存命中)
        var classSpecsWithLocations = context
            .SyntaxProvider.ForAttributeWithMetadataName(
                LocalizationClassAttributeFullName,
                predicate: static (node, _) => node is ClassDeclarationSyntax,
                transform: static (ctx, _) => ExtractClassTarget(ctx)
            )
            .Where(static x => x is not null)
            .Select(static (x, _) => x!);

        // 代码生成模型剥离源码行号位置信息, 防止文件上方增删空行或注释触发全量代码重算
        var codeGenClassSpecs = classSpecsWithLocations
            .Select(static (x, _) => x.Target)
            .Collect()
            .Select(static (arr, _) => new EquatableArray<LocalizationTarget>(arr));

        var diagnosticClassSpecs = classSpecsWithLocations
            .Collect()
            .Select(static (arr, _) => new EquatableArray<LocalizationTargetWithLocation>(arr));

        // 2. 收集 MSBuild 属性约定声明 (可选零代码方式) 以及编译语言版本 (判断是否支持 C# 8+ 可空注解)
        var supportsNullableAnnotations = context.ParseOptionsProvider.Select(
            static (opts, _) =>
                opts is not CSharpParseOptions csOpts
                || csOpts.LanguageVersion >= LanguageVersion.CSharp8
        );

        var msbuildSpec = context
            .AnalyzerConfigOptionsProvider.Combine(supportsNullableAnnotations)
            .Select(static (pair, _) => ExtractMsBuildTarget(pair.Left, pair.Right));

        // 3. 收集并按单文件缓存 JSON 解析结果 (使 CodeGen 与 Diagnostics 共享解析结果, 避免重复解析)
        var parsedJsonFiles = context
            .AdditionalTextsProvider.Where(static f =>
                f.Path.EndsWith(".json", StringComparison.OrdinalIgnoreCase)
            )
            .Select(
                static (f, ct) =>
                    ParsedJsonFile.Create(f.Path, f.GetText(ct)?.ToString() ?? string.Empty)
            )
            .Collect()
            .Select(static (arr, _) => new EquatableArray<ParsedJsonFile>(arr));

        var codeGenCombined = codeGenClassSpecs.Combine(msbuildSpec).Combine(parsedJsonFiles);
        var diagnosticCombined = diagnosticClassSpecs.Combine(msbuildSpec).Combine(parsedJsonFiles);

        context.RegisterSourceOutput(
            codeGenCombined.WithTrackingName("LocalizationCodeGen"),
            static (spc, data) =>
            {
                var targets = MergeTargets(data.Left.Left, data.Left.Right);
                var files = data.Right.Array;
                var usedClasses = new HashSet<string>(StringComparer.Ordinal);
                var usedKeyEnums = new HashSet<string>(StringComparer.Ordinal);

                foreach (var target in targets)
                {
                    if (string.IsNullOrEmpty(target.InvalidReason) is false)
                        continue;

                    var classFullName = GetQualifiedTypeName(target.Namespace, target.ClassName);
                    if (usedClasses.Add(classFullName) is false)
                        continue;

                    var enumFullName = GetQualifiedTypeName(target.Namespace, target.KeyEnumName);
                    if (usedKeyEnums.Add(enumFullName) is false)
                        continue;

                    EmitSourceForTarget(spc, target, files);
                }
            }
        );

        context.RegisterSourceOutput(
            diagnosticCombined.WithTrackingName("LocalizationDiagnostics"),
            static (spc, data) =>
            {
                var targets = MergeTargetsWithLocations(data.Left.Left, data.Left.Right);
                var files = data.Right.Array;
                var validatedPrimaryPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var reportedInvalidPrimaryPaths = new HashSet<string>(
                    StringComparer.OrdinalIgnoreCase
                );
                var usedClasses = new HashSet<string>(StringComparer.Ordinal);
                var usedKeyEnums = new HashSet<string>(StringComparer.Ordinal);

                foreach (var targetWithLocation in targets)
                {
                    ReportDiagnosticsForTarget(
                        spc,
                        targetWithLocation,
                        files,
                        validatedPrimaryPaths,
                        reportedInvalidPrimaryPaths,
                        usedClasses,
                        usedKeyEnums
                    );
                }
            }
        );
    }

    private static string GetQualifiedTypeName(string ns, string typeName) =>
        string.IsNullOrEmpty(ns) ? typeName : $"{ns}.{typeName}";

    private static List<LocalizationTarget> MergeTargets(
        EquatableArray<LocalizationTarget> classTargets,
        LocalizationTarget? msbuildTarget
    )
    {
        var targets = new List<LocalizationTarget>(classTargets.Count + 1);
        foreach (var target in classTargets)
            targets.Add(target);

        if (msbuildTarget is not null)
        {
            var alreadyDeclared = targets.Any(t =>
                string.Equals(t.Namespace, msbuildTarget.Namespace, StringComparison.Ordinal)
                && string.Equals(t.ClassName, msbuildTarget.ClassName, StringComparison.Ordinal)
            );
            if (alreadyDeclared is false)
                targets.Add(msbuildTarget);
        }

        return targets;
    }

    private static List<LocalizationTargetWithLocation> MergeTargetsWithLocations(
        EquatableArray<LocalizationTargetWithLocation> classTargets,
        LocalizationTarget? msbuildTarget
    )
    {
        var targets = new List<LocalizationTargetWithLocation>(classTargets.Count + 1);
        foreach (var target in classTargets)
            targets.Add(target);

        if (msbuildTarget is not null)
        {
            var alreadyDeclared = targets.Any(t =>
                string.Equals(t.Target.Namespace, msbuildTarget.Namespace, StringComparison.Ordinal)
                && string.Equals(
                    t.Target.ClassName,
                    msbuildTarget.ClassName,
                    StringComparison.Ordinal
                )
            );
            if (alreadyDeclared is false)
                targets.Add(new LocalizationTargetWithLocation(msbuildTarget, null));
        }

        return targets;
    }

    private static LocalizationTargetWithLocation? ExtractClassTarget(
        GeneratorAttributeSyntaxContext ctx
    )
    {
        if (
            ctx.TargetNode is not ClassDeclarationSyntax classDecl
            || ctx.TargetSymbol is not INamedTypeSymbol classSymbol
        )
            return null;

        var attr = ctx.Attributes.FirstOrDefault(a =>
            a.AttributeClass?.ToDisplayString() == LocalizationClassAttributeFullName
        );
        if (attr is null)
            return null;

        var location = CreateLocationInfo(classDecl.Identifier.GetLocation());

        string? invalidReason = null;
        if (classDecl.Modifiers.Any(SyntaxKind.PartialKeyword) is false)
            invalidReason = "class must be declared partial";
        else if (classDecl.Modifiers.Any(SyntaxKind.FileKeyword))
            invalidReason = "file-local classes are not supported";
        else if (classSymbol.IsStatic)
            invalidReason = "class cannot be static";
        else if (classSymbol.IsAbstract)
            invalidReason = "class cannot be abstract";
        else if (classSymbol.IsGenericType)
            invalidReason = "class cannot be generic";
        else if (classSymbol.ContainingType is not null)
            invalidReason = "nested classes are not supported";

        var attributeParams = attr!.GetInfo()!;
        var sourceFile = attributeParams.GetParamOrDefault(
            nameof(LocalizationClassOptions.SourceFile),
            LocalizationClassOptions.DefaultSourceFile
        );
        var scope = attributeParams.GetParamOrDefault(
            nameof(LocalizationClassOptions.Scope),
            (string?)null
        );
        var keyEnumName = attributeParams.GetParamOrDefault(
            nameof(LocalizationClassOptions.KeyEnumName),
            (string?)null
        );
        var validateSiblings = attributeParams.GetParamOrDefault(
            nameof(LocalizationClassOptions.ValidateSiblingFiles),
            true
        );

        sourceFile = string.IsNullOrWhiteSpace(sourceFile)
            ? LocalizationClassOptions.DefaultSourceFile
            : sourceFile.Trim();
        scope = string.IsNullOrWhiteSpace(scope) ? null : scope!.Trim();
        keyEnumName = string.IsNullOrWhiteSpace(keyEnumName) ? null : keyEnumName!.Trim();

        var ns = classSymbol.ContainingNamespace.IsGlobalNamespace
            ? string.Empty
            : classSymbol.ContainingNamespace.ToDisplayString();
        var className = classSymbol.Name;
        var accessibility = classSymbol.DeclaredAccessibility.ToCode();
        var finalKeyEnumName = keyEnumName ?? $"{className}Key";
        invalidReason ??= GetIdentifierValidationError(ns, className, finalKeyEnumName);

        var supportsNullableAnnotations =
            classDecl.SyntaxTree.Options is not CSharpParseOptions csOpts
            || csOpts.LanguageVersion >= LanguageVersion.CSharp8;

        var target = new LocalizationTarget(
            ns,
            className,
            accessibility,
            sourceFile,
            scope ?? className,
            finalKeyEnumName,
            validateSiblings,
            supportsNullableAnnotations,
            invalidReason
        );
        return new LocalizationTargetWithLocation(target, location);
    }

    private static LocalizationTarget? ExtractMsBuildTarget(
        AnalyzerConfigOptionsProvider provider,
        bool supportsNullableAnnotations
    )
    {
        var global = provider.GlobalOptions;
        if (
            global.TryGetValue("build_property.HkwLocalizationPrimaryFile", out var primaryFile)
                is false
            || string.IsNullOrWhiteSpace(primaryFile)
        )
        {
            return null;
        }

        global.TryGetValue("build_property.HkwLocalizationNamespace", out var ns);
        global.TryGetValue("build_property.HkwLocalizationClassName", out var className);
        global.TryGetValue("build_property.HkwLocalizationScope", out var scope);
        global.TryGetValue("build_property.HkwLocalizationKeyEnumName", out var keyEnumName);
        global.TryGetValue("build_property.HkwLocalizationValidateSiblings", out var validateRaw);

        var finalNamespace = string.IsNullOrWhiteSpace(ns) ? "Localization" : ns!.Trim();
        var finalClass = string.IsNullOrWhiteSpace(className) ? "Lang" : className!.Trim();
        var finalScope = string.IsNullOrWhiteSpace(scope) ? finalClass : scope!.Trim();
        var finalKeyEnum = string.IsNullOrWhiteSpace(keyEnumName)
            ? $"{finalClass}Key"
            : keyEnumName!.Trim();
        var validate =
            string.Equals(validateRaw, "false", StringComparison.OrdinalIgnoreCase) is false;

        return new LocalizationTarget(
            finalNamespace,
            finalClass,
            "public",
            primaryFile.Trim(),
            finalScope,
            finalKeyEnum,
            validate,
            supportsNullableAnnotations,
            GetIdentifierValidationError(finalNamespace, finalClass, finalKeyEnum)
        );
    }

    private static string? GetIdentifierValidationError(
        string ns,
        string className,
        string keyEnumName
    )
    {
        if (IsValidNamespace(ns) is false)
            return $"namespace '{ns}' is not a valid C# namespace";
        if (SyntaxFacts.IsValidIdentifier(className) is false)
            return $"class name '{className}' is not a valid C# identifier";
        if (SyntaxFacts.IsValidIdentifier(keyEnumName) is false)
            return $"key enum name '{keyEnumName}' is not a valid C# identifier";
        if (string.Equals(keyEnumName, className, StringComparison.Ordinal))
            return "class name and key enum name cannot be identical";
        return null;
    }

    private static bool IsValidNamespace(string ns)
    {
        if (string.IsNullOrEmpty(ns))
            return true;
        return ns.Split('.')
            .All(part =>
                string.IsNullOrEmpty(part) is false && SyntaxFacts.IsValidIdentifier(part)
            );
    }

    private static DiagnosticLocationInfo? CreateLocationInfo(Location location)
    {
        if (location == Location.None)
            return null;

        var lineSpan = location.GetLineSpan();
        if (string.IsNullOrEmpty(lineSpan.Path))
            return null;

        return new DiagnosticLocationInfo(lineSpan.Path, location.SourceSpan, lineSpan.Span);
    }

    private static List<ParsedJsonFile> MatchPrimaryFiles(
        LocalizationTarget target,
        ImmutableArray<ParsedJsonFile> jsonFiles
    )
    {
        var normalizedTargetSuffix = NormalizeRelativePath(target.SourceFile);
        var matches = new List<ParsedJsonFile>();
        if (string.IsNullOrEmpty(normalizedTargetSuffix))
            return matches;

        foreach (var f in jsonFiles)
        {
            var p = f.Path.Replace('\\', '/');
            if (
                p.EndsWith("/" + normalizedTargetSuffix, StringComparison.OrdinalIgnoreCase)
                || string.Equals(p, normalizedTargetSuffix, StringComparison.OrdinalIgnoreCase)
                || string.Equals(
                    Path.GetFileName(p),
                    normalizedTargetSuffix,
                    StringComparison.OrdinalIgnoreCase
                )
            )
            {
                matches.Add(f);
            }
        }
        matches.Sort(
            static (a, b) =>
                string.Compare(
                    a.Path.Replace('\\', '/'),
                    b.Path.Replace('\\', '/'),
                    StringComparison.OrdinalIgnoreCase
                )
        );
        return matches;
    }

    private static string NormalizeRelativePath(string path)
    {
        var normalized = path.Replace('\\', '/').Trim();
        while (normalized.StartsWith("./", StringComparison.Ordinal))
            normalized = normalized.Substring(2);
        normalized = normalized.TrimStart('/');
        return normalized;
    }

    private static List<GeneratedItem> CollectValidItems(
        LocalizationTarget target,
        ParsedJsonFile primaryFile,
        SourceProductionContext? diagnosticContext,
        Dictionary<string, GeneratedItem>? primaryByRawKey
    )
    {
        var primaryFileName = Path.GetFileName(primaryFile.Path);
        var entries = primaryFile.Entries.Array;
        var items = new List<GeneratedItem>(entries.Length);
        var usedMemberNames = new HashSet<string>(StringComparer.Ordinal);

        foreach (var entry in entries)
        {
            var (identifier, formatSuffix) = ToCSharpIdentifier(entry.RawKey);
            var keyLoc = CreateJsonLocation(primaryFile.Path, entry.KeySpan, entry.KeyLineSpan);

            if (
                ReservedMemberNames.Contains(formatSuffix)
                || string.Equals(formatSuffix, target.ClassName, StringComparison.Ordinal)
                || string.Equals(formatSuffix, target.KeyEnumName, StringComparison.Ordinal)
                || usedMemberNames.Contains(formatSuffix)
            )
            {
                diagnosticContext?.ReportDiagnostic(
                    Diagnostic.Create(
                        LocalizationDiagnostics.DuplicateIdentifier,
                        keyLoc,
                        entry.RawKey,
                        identifier
                    )
                );
                continue;
            }

            var placeholders = TemplatePlaceholderParser.ExtractPlaceholders(
                entry.Value,
                out var invalidPlaceholderDetail
            );
            if (invalidPlaceholderDetail is not null)
            {
                var valLoc = CreateJsonLocation(
                    primaryFile.Path,
                    entry.ValueSpan,
                    entry.ValueLineSpan
                );
                diagnosticContext?.ReportDiagnostic(
                    Diagnostic.Create(
                        LocalizationDiagnostics.InvalidPlaceholder,
                        valLoc,
                        entry.RawKey,
                        primaryFileName,
                        invalidPlaceholderDetail,
                        TemplatePlaceholderParser.MaxPlaceholderCount - 1
                    )
                );
                continue;
            }

            if (
                diagnosticContext is not null
                && TemplatePlaceholderParser.HasSparsePlaceholders(placeholders)
            )
            {
                var valLoc = CreateJsonLocation(
                    primaryFile.Path,
                    entry.ValueSpan,
                    entry.ValueLineSpan
                );
                diagnosticContext.Value.ReportDiagnostic(
                    Diagnostic.Create(
                        LocalizationDiagnostics.SparsePlaceholders,
                        valLoc,
                        entry.RawKey,
                        primaryFileName,
                        string.Join(", ", placeholders)
                    )
                );
            }

            string? formatMethodName = null;
            if (placeholders.Count > 0)
            {
                formatMethodName = $"Format_{formatSuffix}";
                if (
                    ReservedMemberNames.Contains(formatMethodName)
                    || string.Equals(formatMethodName, target.ClassName, StringComparison.Ordinal)
                    || string.Equals(formatMethodName, target.KeyEnumName, StringComparison.Ordinal)
                    || usedMemberNames.Contains(formatMethodName)
                )
                {
                    diagnosticContext?.ReportDiagnostic(
                        Diagnostic.Create(
                            LocalizationDiagnostics.DuplicateIdentifier,
                            keyLoc,
                            entry.RawKey,
                            formatMethodName
                        )
                    );
                    continue;
                }
            }

            usedMemberNames.Add(formatSuffix);
            if (formatMethodName is not null)
                usedMemberNames.Add(formatMethodName);

            var item = new GeneratedItem(
                entry.RawKey,
                identifier,
                formatSuffix,
                entry.Value,
                placeholders
            );
            items.Add(item);
            if (primaryByRawKey is not null)
                primaryByRawKey[entry.RawKey] = item;
        }

        return items;
    }

    private static void EmitSourceForTarget(
        SourceProductionContext spc,
        LocalizationTarget target,
        ImmutableArray<ParsedJsonFile> jsonFiles
    )
    {
        if (string.IsNullOrEmpty(target.InvalidReason) is false)
            return;

        var matches = MatchPrimaryFiles(target, jsonFiles);
        if (matches.Count == 0)
            return;

        var primaryFile = matches[0];
        if (primaryFile.Succeed is false)
            return;

        var items = CollectValidItems(
            target,
            primaryFile,
            diagnosticContext: null,
            primaryByRawKey: null
        );

        var source = LocalizationSourceWriter.Write(target, items);
        var hintPrefix = GetQualifiedTypeName(target.Namespace, target.ClassName);
        spc.AddSource($"{hintPrefix}.Localization.g.cs", SourceText.From(source, Encoding.UTF8));
    }

    private static void ReportDiagnosticsForTarget(
        SourceProductionContext spc,
        LocalizationTargetWithLocation targetWithLocation,
        ImmutableArray<ParsedJsonFile> jsonFiles,
        HashSet<string> validatedPrimaryPaths,
        HashSet<string> reportedInvalidPrimaryPaths,
        HashSet<string> usedClasses,
        HashSet<string> usedKeyEnums
    )
    {
        var target = targetWithLocation.Target;
        var targetLocation = targetWithLocation.Location?.ToLocation() ?? Location.None;

        if (string.IsNullOrEmpty(target.InvalidReason) is false)
        {
            spc.ReportDiagnostic(
                Diagnostic.Create(
                    LocalizationDiagnostics.InvalidClassDeclaration,
                    targetLocation,
                    target.ClassName,
                    target.InvalidReason
                )
            );
            return;
        }

        var classFullName = GetQualifiedTypeName(target.Namespace, target.ClassName);
        if (usedClasses.Add(classFullName) is false)
        {
            spc.ReportDiagnostic(
                Diagnostic.Create(
                    LocalizationDiagnostics.InvalidClassDeclaration,
                    targetLocation,
                    target.ClassName,
                    $"duplicate [LocalizationClass] declaration on partial class '{classFullName}'"
                )
            );
            return;
        }

        var enumFullName = GetQualifiedTypeName(target.Namespace, target.KeyEnumName);
        if (usedKeyEnums.Add(enumFullName) is false)
        {
            spc.ReportDiagnostic(
                Diagnostic.Create(
                    LocalizationDiagnostics.InvalidClassDeclaration,
                    targetLocation,
                    target.ClassName,
                    $"key enum name '{enumFullName}' conflicts with another [LocalizationClass] declaration"
                )
            );
            return;
        }

        var matches = MatchPrimaryFiles(target, jsonFiles);
        if (matches.Count == 0)
        {
            spc.ReportDiagnostic(
                Diagnostic.Create(
                    LocalizationDiagnostics.PrimaryFileNotFound,
                    targetLocation,
                    target.SourceFile,
                    target.ClassName
                )
            );
            return;
        }

        if (matches.Count > 1)
        {
            var matchedPaths = string.Join(", ", matches.Select(m => m.Path));
            spc.ReportDiagnostic(
                Diagnostic.Create(
                    LocalizationDiagnostics.AmbiguousPrimaryFile,
                    targetLocation,
                    target.SourceFile,
                    target.ClassName,
                    matchedPaths
                )
            );
        }

        var primaryFile = matches[0];
        var primaryFileName = Path.GetFileName(primaryFile.Path);
        if (primaryFile.Succeed is false)
        {
            if (reportedInvalidPrimaryPaths.Add(primaryFile.Path))
            {
                var errLoc = CreateJsonLocation(
                    primaryFile.Path,
                    primaryFile.ErrorSpan,
                    primaryFile.ErrorLineSpan
                );
                spc.ReportDiagnostic(
                    Diagnostic.Create(
                        LocalizationDiagnostics.InvalidJson,
                        errLoc,
                        primaryFileName,
                        primaryFile.ErrorMessage ?? "Unknown error"
                    )
                );
            }
            return;
        }

        var primaryByRawKey = new Dictionary<string, GeneratedItem>(StringComparer.Ordinal);
        CollectValidItems(target, primaryFile, spc, primaryByRawKey);

        // 校验同目录下的附属语言 JSON 文件 (同一主文件只校验一次以避免重复诊断)
        if (target.ValidateSiblingFiles && validatedPrimaryPaths.Add(primaryFile.Path))
        {
            ValidateSiblingFiles(spc, primaryFile.Path, primaryByRawKey, jsonFiles);
        }
    }

    private static Location CreateJsonLocation(
        string filePath,
        TextSpan span,
        LinePositionSpan lineSpan
    )
    {
        if (string.IsNullOrEmpty(filePath))
            return Location.None;
        return Location.Create(filePath, span, lineSpan);
    }

    private static void ValidateSiblingFiles(
        SourceProductionContext spc,
        string primaryPath,
        Dictionary<string, GeneratedItem> primaryByRawKey,
        ImmutableArray<ParsedJsonFile> allFiles
    )
    {
        var primaryDir = Path.GetDirectoryName(primaryPath) ?? string.Empty;
        foreach (var file in allFiles)
        {
            if (string.Equals(file.Path, primaryPath, StringComparison.OrdinalIgnoreCase))
                continue;

            var dir = Path.GetDirectoryName(file.Path) ?? string.Empty;
            if (string.Equals(dir, primaryDir, StringComparison.OrdinalIgnoreCase) is false)
                continue;

            var fileName = Path.GetFileName(file.Path);
            if (file.Succeed is false)
            {
                var errLoc = CreateJsonLocation(file.Path, file.ErrorSpan, file.ErrorLineSpan);
                spc.ReportDiagnostic(
                    Diagnostic.Create(
                        LocalizationDiagnostics.InvalidJson,
                        errLoc,
                        fileName,
                        file.ErrorMessage ?? "Unknown error"
                    )
                );
                continue;
            }

            var siblingMap = new Dictionary<string, MinimalJsonFlattener.JsonEntry>(
                StringComparer.Ordinal
            );
            foreach (var e in file.Entries)
                siblingMap[e.RawKey] = e;

            var fileStartLoc = CreateJsonLocation(
                file.Path,
                default,
                new LinePositionSpan(new LinePosition(0, 0), new LinePosition(0, 0))
            );

            // 检查缺失键和占位符一致性
            foreach (var kv in primaryByRawKey)
            {
                if (siblingMap.TryGetValue(kv.Key, out var siblingEntry) is false)
                {
                    spc.ReportDiagnostic(
                        Diagnostic.Create(
                            LocalizationDiagnostics.MissingTranslationKey,
                            fileStartLoc,
                            kv.Key,
                            fileName
                        )
                    );
                    continue;
                }

                var valLoc = CreateJsonLocation(
                    file.Path,
                    siblingEntry.ValueSpan,
                    siblingEntry.ValueLineSpan
                );
                var siblingPlaceholders = TemplatePlaceholderParser.ExtractPlaceholders(
                    siblingEntry.Value,
                    out var invalidSiblingPlaceholder
                );
                if (invalidSiblingPlaceholder is not null)
                {
                    spc.ReportDiagnostic(
                        Diagnostic.Create(
                            LocalizationDiagnostics.InvalidPlaceholder,
                            valLoc,
                            kv.Key,
                            fileName,
                            invalidSiblingPlaceholder,
                            TemplatePlaceholderParser.MaxPlaceholderCount - 1
                        )
                    );
                    continue;
                }

                if (kv.Value.Placeholders.SequenceEqual(siblingPlaceholders) is false)
                {
                    spc.ReportDiagnostic(
                        Diagnostic.Create(
                            LocalizationDiagnostics.PlaceholderMismatch,
                            valLoc,
                            kv.Key,
                            fileName,
                            string.Join(", ", siblingPlaceholders),
                            string.Join(", ", kv.Value.Placeholders)
                        )
                    );
                }
            }

            // 检查孤儿/废弃键
            foreach (var kv in siblingMap)
            {
                if (primaryByRawKey.ContainsKey(kv.Key) is false)
                {
                    var keyLoc = CreateJsonLocation(
                        file.Path,
                        kv.Value.KeySpan,
                        kv.Value.KeyLineSpan
                    );
                    spc.ReportDiagnostic(
                        Diagnostic.Create(
                            LocalizationDiagnostics.OrphanTranslationKey,
                            keyLoc,
                            kv.Key,
                            fileName
                        )
                    );
                }
            }
        }
    }

    private static (string Identifier, string FormatSuffix) ToCSharpIdentifier(string rawKey)
    {
        var sb = new StringBuilder(rawKey.Length + 1);
        for (var i = 0; i < rawKey.Length; i++)
        {
            var ch = rawKey[i];
            if (i == 0)
            {
                if (SyntaxFacts.IsIdentifierStartCharacter(ch))
                {
                    sb.Append(ch);
                }
                else if (SyntaxFacts.IsIdentifierPartCharacter(ch))
                {
                    // 首字符为数字等合法标识符续字符时保留字符并补下划线前缀 (如 "123" -> "_123")
                    sb.Append('_');
                    sb.Append(ch);
                }
                else
                {
                    sb.Append('_');
                }
            }
            else if (SyntaxFacts.IsIdentifierPartCharacter(ch))
                sb.Append(ch);
            else
                sb.Append('_');
        }
        if (sb.Length == 0)
            sb.Append('_');

        var candidate = sb.ToString();
        if (SyntaxFacts.GetKeywordKind(candidate) != SyntaxKind.None)
            return ("@" + candidate, candidate);
        return (candidate, candidate);
    }

    private readonly struct LocalizationClassOptions
    {
        public const string SourceFile = "SourceFile";
        public const string DefaultSourceFile = "en.json";
        public const string Scope = "Scope";
        public const string KeyEnumName = "KeyEnumName";
        public const string ValidateSiblingFiles = "ValidateSiblingFiles";
    }
}

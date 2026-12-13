using System.Collections.Immutable;
using System.Globalization;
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
    private const int MaxPlaceholderCount = 32;

    private static readonly HashSet<string> ReservedMemberNames = new(StringComparer.Ordinal)
    {
        "ScopeName",
        "Instance",
        "Scope",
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
        "Equals",
        "GetHashCode",
        "GetType",
        "ToString",
        "Finalize",
        "MemberwiseClone",
    };

    private static readonly DiagnosticDescriptor DiagInvalidJson = new(
        id: "HKWLOC001",
        title: "Invalid localization JSON",
        messageFormat: "Failed to parse localization JSON '{0}': {1}",
        category: "HKW.Localization",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    private static readonly DiagnosticDescriptor DiagDuplicateIdentifier = new(
        id: "HKWLOC002",
        title: "Duplicate or reserved localization identifier",
        messageFormat: "Localization key '{0}' produces duplicate or reserved C# identifier '{1}'",
        category: "HKW.Localization",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    private static readonly DiagnosticDescriptor DiagPlaceholderMismatch = new(
        id: "HKWLOC003",
        title: "Localization placeholder mismatch",
        messageFormat: "Key '{0}' in '{1}' has placeholders [{2}], which does not match primary language [{3}]",
        category: "HKW.Localization",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    private static readonly DiagnosticDescriptor DiagMissingTranslationKey = new(
        id: "HKWLOC004",
        title: "Missing translation key in sibling language file",
        messageFormat: "Key '{0}' defined in primary language is missing in '{1}'",
        category: "HKW.Localization",
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true
    );

    private static readonly DiagnosticDescriptor DiagOrphanTranslationKey = new(
        id: "HKWLOC005",
        title: "Orphan translation key in sibling language file",
        messageFormat: "Key '{0}' in '{1}' does not exist in primary language file",
        category: "HKW.Localization",
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true
    );

    private static readonly DiagnosticDescriptor DiagPrimaryFileNotFound = new(
        id: "HKWLOC006",
        title: "Primary localization file not found",
        messageFormat: "Primary localization file '{0}' for class '{1}' was not found in AdditionalFiles",
        category: "HKW.Localization",
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true
    );

    private static readonly DiagnosticDescriptor DiagInvalidClassDeclaration = new(
        id: "HKWLOC007",
        title: "Invalid LocalizationClass declaration",
        messageFormat: "Class '{0}' marked with [LocalizationClass] is invalid: {1}",
        category: "HKW.Localization",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    private static readonly DiagnosticDescriptor DiagInvalidPlaceholder = new(
        id: "HKWLOC008",
        title: "Invalid localization placeholder or template",
        messageFormat: "Key '{0}' in '{1}' has invalid placeholder or template syntax '{2}' (index must be in range [0, {3}])",
        category: "HKW.Localization",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    private static readonly DiagnosticDescriptor DiagAmbiguousPrimaryFile = new(
        id: "HKWLOC009",
        title: "Ambiguous primary localization file match",
        messageFormat: "Primary localization file '{0}' for class '{1}' matched multiple AdditionalFiles: {2}",
        category: "HKW.Localization",
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true
    );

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

        // 2. 收集 MSBuild 属性约定声明 (可选零代码方式)
        var msbuildSpec = context.AnalyzerConfigOptionsProvider.Select(
            static (opts, _) => ExtractMsBuildTarget(opts)
        );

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
                var files = data.Right.AsImmutableArray();

                foreach (var target in targets)
                    EmitSourceForTarget(spc, target, files);
            }
        );

        context.RegisterSourceOutput(
            diagnosticCombined.WithTrackingName("LocalizationDiagnostics"),
            static (spc, data) =>
            {
                var targets = MergeTargetsWithLocations(data.Left.Left, data.Left.Right);
                var files = data.Right.AsImmutableArray();
                var validatedPrimaryPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                foreach (var targetWithLocation in targets)
                    ReportDiagnosticsForTarget(
                        spc,
                        targetWithLocation,
                        files,
                        validatedPrimaryPaths
                    );
            }
        );
    }

    private static List<LocalizationTarget> MergeTargets(
        EquatableArray<LocalizationTarget> classTargets,
        LocalizationTarget? msbuildTarget
    )
    {
        var targets = new List<LocalizationTarget>(classTargets.Length + 1);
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
        var targets = new List<LocalizationTargetWithLocation>(classTargets.Length + 1);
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

        var target = new LocalizationTarget(
            ns,
            className,
            accessibility,
            sourceFile,
            scope ?? className,
            finalKeyEnumName,
            validateSiblings,
            invalidReason
        );
        return new LocalizationTargetWithLocation(target, location);
    }

    private static LocalizationTarget? ExtractMsBuildTarget(AnalyzerConfigOptionsProvider provider)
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
        var normalizedTargetSuffix = target.SourceFile.Replace('\\', '/');
        var matches = new List<ParsedJsonFile>();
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

    private static List<GeneratedItem> CollectValidItems(
        LocalizationTarget target,
        ParsedJsonFile primaryFile,
        SourceProductionContext? diagnosticContext,
        Dictionary<string, GeneratedItem>? primaryByRawKey
    )
    {
        var primaryFileName = Path.GetFileName(primaryFile.Path);
        var entries = primaryFile.Entries.AsImmutableArray();
        var items = new List<GeneratedItem>(entries.Length);
        var usedMemberNames = new HashSet<string>(StringComparer.Ordinal);

        foreach (var entry in entries)
        {
            var (identifier, formatSuffix) = ToCSharpIdentifier(entry.RawKey);
            var keyLoc = CreateJsonLocation(primaryFile.Path, entry.KeySpan, entry.KeyLineSpan);

            if (
                ReservedMemberNames.Contains(formatSuffix)
                || string.Equals(formatSuffix, target.ClassName, StringComparison.Ordinal)
                || usedMemberNames.Contains(formatSuffix)
            )
            {
                diagnosticContext?.ReportDiagnostic(
                    Diagnostic.Create(DiagDuplicateIdentifier, keyLoc, entry.RawKey, identifier)
                );
                continue;
            }

            var placeholders = ExtractPlaceholders(entry.Value, out var invalidPlaceholderDetail);
            if (invalidPlaceholderDetail is not null)
            {
                var valLoc = CreateJsonLocation(
                    primaryFile.Path,
                    entry.ValueSpan,
                    entry.ValueLineSpan
                );
                diagnosticContext?.ReportDiagnostic(
                    Diagnostic.Create(
                        DiagInvalidPlaceholder,
                        valLoc,
                        entry.RawKey,
                        primaryFileName,
                        invalidPlaceholderDetail,
                        MaxPlaceholderCount - 1
                    )
                );
                continue;
            }

            string? formatMethodName = null;
            if (placeholders.Count > 0)
            {
                formatMethodName = $"Format_{formatSuffix}";
                if (
                    ReservedMemberNames.Contains(formatMethodName)
                    || string.Equals(formatMethodName, target.ClassName, StringComparison.Ordinal)
                    || usedMemberNames.Contains(formatMethodName)
                )
                {
                    diagnosticContext?.ReportDiagnostic(
                        Diagnostic.Create(
                            DiagDuplicateIdentifier,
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

        // 输出强类型 C# 源码
        var source = EmitCSharpSource(target, items);
        var hintPrefix = string.IsNullOrEmpty(target.Namespace)
            ? target.ClassName
            : $"{target.Namespace}.{target.ClassName}";
        spc.AddSource($"{hintPrefix}.Localization.g.cs", SourceText.From(source, Encoding.UTF8));
    }

    private static void ReportDiagnosticsForTarget(
        SourceProductionContext spc,
        LocalizationTargetWithLocation targetWithLocation,
        ImmutableArray<ParsedJsonFile> jsonFiles,
        HashSet<string> validatedPrimaryPaths
    )
    {
        var target = targetWithLocation.Target;
        var targetLocation = targetWithLocation.Location?.ToLocation() ?? Location.None;

        if (string.IsNullOrEmpty(target.InvalidReason) is false)
        {
            spc.ReportDiagnostic(
                Diagnostic.Create(
                    DiagInvalidClassDeclaration,
                    targetLocation,
                    target.ClassName,
                    target.InvalidReason
                )
            );
            return;
        }

        var matches = MatchPrimaryFiles(target, jsonFiles);
        if (matches.Count == 0)
        {
            spc.ReportDiagnostic(
                Diagnostic.Create(
                    DiagPrimaryFileNotFound,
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
                    DiagAmbiguousPrimaryFile,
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
            var errLoc = CreateJsonLocation(
                primaryFile.Path,
                primaryFile.ErrorSpan,
                primaryFile.ErrorLineSpan
            );
            spc.ReportDiagnostic(
                Diagnostic.Create(
                    DiagInvalidJson,
                    errLoc,
                    primaryFileName,
                    primaryFile.ErrorMessage ?? "Unknown error"
                )
            );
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
                        DiagInvalidJson,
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
                        Diagnostic.Create(DiagMissingTranslationKey, fileStartLoc, kv.Key, fileName)
                    );
                    continue;
                }

                var valLoc = CreateJsonLocation(
                    file.Path,
                    siblingEntry.ValueSpan,
                    siblingEntry.ValueLineSpan
                );
                var siblingPlaceholders = ExtractPlaceholders(
                    siblingEntry.Value,
                    out var invalidSiblingPlaceholder
                );
                if (invalidSiblingPlaceholder is not null)
                {
                    spc.ReportDiagnostic(
                        Diagnostic.Create(
                            DiagInvalidPlaceholder,
                            valLoc,
                            kv.Key,
                            fileName,
                            invalidSiblingPlaceholder,
                            MaxPlaceholderCount - 1
                        )
                    );
                    continue;
                }

                if (kv.Value.Placeholders.SequenceEqual(siblingPlaceholders) is false)
                {
                    spc.ReportDiagnostic(
                        Diagnostic.Create(
                            DiagPlaceholderMismatch,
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
                        Diagnostic.Create(DiagOrphanTranslationKey, keyLoc, kv.Key, fileName)
                    );
                }
            }
        }
    }

    private static string EmitCSharpSource(LocalizationTarget target, List<GeneratedItem> items) =>
        LocalizationSourceWriter.Write(target, items);

    internal static List<int> ExtractPlaceholders(string template, out string? invalidDetail)
    {
        invalidDetail = null;
        var indexes = new SortedSet<int>();
        if (string.IsNullOrEmpty(template))
            return [];

        if (ScanTemplateSegment(template, indexes, out invalidDetail) is false)
            return [];

        return indexes.ToList();
    }

    private static bool ScanTemplateSegment(
        string template,
        SortedSet<int> indexes,
        out string? invalidDetail
    )
    {
        invalidDetail = null;
        var i = 0;
        while (i < template.Length)
        {
            var ch = template[i];
            if (ch == '{')
            {
                if (i + 1 < template.Length && template[i + 1] == '{')
                {
                    i += 2;
                    continue;
                }

                if (
                    TryScanPluralBlock(template, i, indexes, out var pluralEnd, out var pluralError)
                )
                {
                    i = pluralEnd + 1;
                    continue;
                }

                if (pluralError is not null)
                {
                    invalidDetail = pluralError;
                    return false;
                }

                if (
                    TryScanStandardPlaceholder(
                        template,
                        i,
                        indexes,
                        out var placeholderEnd,
                        out var placeholderError
                    )
                )
                {
                    i = placeholderEnd + 1;
                    continue;
                }

                invalidDetail = placeholderError ?? "{";
                return false;
            }

            if (ch == '}')
            {
                if (i + 1 < template.Length && template[i + 1] == '}')
                {
                    i += 2;
                    continue;
                }

                invalidDetail = "}";
                return false;
            }

            i++;
        }

        return true;
    }

    private static bool TryScanStandardPlaceholder(
        string template,
        int startBrace,
        SortedSet<int> indexes,
        out int closingBrace,
        out string? error
    )
    {
        closingBrace = -1;
        error = null;

        var start = startBrace + 1;
        var pos = start;
        if (pos < template.Length && template[pos] == '-')
            pos++;
        var digitStart = pos;
        while (pos < template.Length && char.IsDigit(template[pos]))
            pos++;

        if (pos == digitStart)
        {
            var previewEnd = template.IndexOf('}', start);
            error =
                previewEnd >= 0
                    ? template.Substring(startBrace, previewEnd - startBrace + 1)
                    : template.Substring(startBrace);
            return false;
        }

        var token = template.Substring(start, pos - start);
        if (
            int.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out var idx)
                is false
            || idx < 0
            || idx >= MaxPlaceholderCount
        )
        {
            error = token;
            return false;
        }

        // 标准 .NET 复合格式: {index[,alignment][:formatString]}
        if (pos < template.Length && template[pos] == ',')
        {
            pos++;
            while (pos < template.Length && char.IsWhiteSpace(template[pos]))
                pos++;
            if (pos < template.Length && (template[pos] == '+' || template[pos] == '-'))
                pos++;
            var alignStart = pos;
            while (pos < template.Length && char.IsDigit(template[pos]))
                pos++;
            if (pos == alignStart)
            {
                error = template.Substring(startBrace, Math.Min(24, template.Length - startBrace));
                return false;
            }
            while (pos < template.Length && char.IsWhiteSpace(template[pos]))
                pos++;
        }

        if (pos < template.Length && template[pos] == ':')
        {
            pos++;
            while (pos < template.Length && template[pos] != '}')
            {
                if (template[pos] == '{')
                {
                    error = template.Substring(
                        startBrace,
                        Math.Min(24, template.Length - startBrace)
                    );
                    return false;
                }
                pos++;
            }
        }

        if (pos >= template.Length || template[pos] != '}')
        {
            error = template.Substring(startBrace);
            return false;
        }

        indexes.Add(idx);
        closingBrace = pos;
        return true;
    }

    private static bool TryScanPluralBlock(
        string text,
        int startBrace,
        SortedSet<int> indexes,
        out int closingBrace,
        out string? error
    )
    {
        closingBrace = -1;
        error = null;

        var comma1 = FindCommaBeforeCloseBrace(text, startBrace + 1);
        if (comma1 < 0)
            return false;

        var idxToken = text.Substring(startBrace + 1, comma1 - startBrace - 1).Trim();
        if (string.IsNullOrEmpty(idxToken))
            return false;

        var comma2 = FindCommaBeforeCloseBrace(text, comma1 + 1);
        if (comma2 < 0)
            return false;

        var kindToken = text.Substring(comma1 + 1, comma2 - comma1 - 1).Trim();
        if (string.Equals(kindToken, "plural", StringComparison.OrdinalIgnoreCase) is false)
            return false;

        if (
            int.TryParse(
                idxToken,
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out var argIndex
            )
                is false
            || argIndex < 0
            || argIndex >= MaxPlaceholderCount
        )
        {
            error = idxToken;
            return false;
        }

        indexes.Add(argIndex);
        var pos = comma2 + 1;
        var caseCount = 0;

        while (pos < text.Length)
        {
            while (pos < text.Length && char.IsWhiteSpace(text[pos]))
                pos++;

            if (pos < text.Length && text[pos] == '}')
            {
                if (caseCount == 0)
                {
                    error = text.Substring(startBrace, pos - startBrace + 1);
                    return false;
                }
                closingBrace = pos;
                return true;
            }

            var selStart = pos;
            while (
                pos < text.Length
                && text[pos] != '{'
                && text[pos] != '}'
                && char.IsWhiteSpace(text[pos]) is false
            )
                pos++;
            var selector = text.Substring(selStart, pos - selStart).Trim();

            while (pos < text.Length && char.IsWhiteSpace(text[pos]))
                pos++;

            if (pos >= text.Length || text[pos] != '{' || string.IsNullOrEmpty(selector))
            {
                error = text.Substring(startBrace, Math.Min(32, text.Length - startBrace));
                return false;
            }

            pos++;
            var bodyStart = pos;
            var depth = 1;
            var escapedBraceBalance = 0;
            while (pos < text.Length && depth > 0)
            {
                if (text[pos] == '{')
                {
                    if (pos + 1 < text.Length && text[pos + 1] == '{')
                    {
                        escapedBraceBalance++;
                        pos += 2;
                        continue;
                    }
                    depth++;
                    pos++;
                }
                else if (text[pos] == '}')
                {
                    if (depth > 1)
                    {
                        depth--;
                        pos++;
                    }
                    else if (
                        escapedBraceBalance > 0
                        && pos + 1 < text.Length
                        && text[pos + 1] == '}'
                    )
                    {
                        escapedBraceBalance--;
                        pos += 2;
                    }
                    else
                    {
                        depth--;
                        pos++;
                    }
                }
                else
                {
                    pos++;
                }
            }

            if (depth != 0)
            {
                error = text.Substring(startBrace, Math.Min(32, text.Length - startBrace));
                return false;
            }

            var body = text.Substring(bodyStart, pos - bodyStart - 1);
            if (ScanTemplateSegment(body, indexes, out var bodyError) is false)
            {
                error = bodyError;
                return false;
            }

            caseCount++;
        }

        error = text.Substring(startBrace, Math.Min(32, text.Length - startBrace));
        return false;
    }

    private static int FindCommaBeforeCloseBrace(string text, int startIndex)
    {
        for (var i = startIndex; i < text.Length; i++)
        {
            var ch = text[i];
            if (ch == ',')
                return i;
            if (ch == '}' || ch == '{')
                return -1;
        }
        return -1;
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

    private readonly struct EquatableArray<T> : IEquatable<EquatableArray<T>>
        where T : IEquatable<T>
    {
        private readonly ImmutableArray<T> _array;

        public int Length => _array.IsDefault ? 0 : _array.Length;

        public EquatableArray(ImmutableArray<T> array)
        {
            _array = array;
        }

        public ImmutableArray<T> AsImmutableArray() =>
            _array.IsDefault ? ImmutableArray<T>.Empty : _array;

        public ImmutableArray<T>.Enumerator GetEnumerator() => AsImmutableArray().GetEnumerator();

        public bool Equals(EquatableArray<T> other)
        {
            var left = AsImmutableArray();
            var right = other.AsImmutableArray();
            if (left.Length != right.Length)
                return false;

            for (var i = 0; i < left.Length; i++)
            {
                if (left[i].Equals(right[i]) is false)
                    return false;
            }
            return true;
        }

        public override bool Equals(object? obj) => obj is EquatableArray<T> other && Equals(other);

        public override int GetHashCode()
        {
            var arr = AsImmutableArray();
            unchecked
            {
                var hash = 17;
                foreach (var item in arr)
                    hash = (hash * 31) + (item is null ? 0 : item.GetHashCode());
                return hash;
            }
        }
    }

    internal sealed class DiagnosticLocationInfo : IEquatable<DiagnosticLocationInfo>
    {
        public string FilePath { get; }
        public TextSpan TextSpan { get; }
        public LinePositionSpan LineSpan { get; }

        public DiagnosticLocationInfo(string filePath, TextSpan textSpan, LinePositionSpan lineSpan)
        {
            FilePath = filePath;
            TextSpan = textSpan;
            LineSpan = lineSpan;
        }

        public Location ToLocation() => Location.Create(FilePath, TextSpan, LineSpan);

        public bool Equals(DiagnosticLocationInfo? other)
        {
            if (other is null)
                return false;
            if (ReferenceEquals(this, other))
                return true;

            return string.Equals(FilePath, other.FilePath, StringComparison.Ordinal)
                && TextSpan.Equals(other.TextSpan)
                && LineSpan.Equals(other.LineSpan);
        }

        public override bool Equals(object? obj) =>
            obj is DiagnosticLocationInfo other && Equals(other);

        public override int GetHashCode()
        {
            unchecked
            {
                var hash = StringComparer.Ordinal.GetHashCode(FilePath);
                hash = (hash * 397) ^ TextSpan.GetHashCode();
                hash = (hash * 397) ^ LineSpan.GetHashCode();
                return hash;
            }
        }
    }

    internal sealed class LocalizationTargetWithLocation
        : IEquatable<LocalizationTargetWithLocation>
    {
        public LocalizationTarget Target { get; }
        public DiagnosticLocationInfo? Location { get; }

        public LocalizationTargetWithLocation(
            LocalizationTarget target,
            DiagnosticLocationInfo? location
        )
        {
            Target = target;
            Location = location;
        }

        public bool Equals(LocalizationTargetWithLocation? other)
        {
            if (other is null)
                return false;
            if (ReferenceEquals(this, other))
                return true;

            return Target.Equals(other.Target) && Equals(Location, other.Location);
        }

        public override bool Equals(object? obj) =>
            obj is LocalizationTargetWithLocation other && Equals(other);

        public override int GetHashCode()
        {
            unchecked
            {
                var hash = Target.GetHashCode();
                hash = (hash * 397) ^ (Location is null ? 0 : Location.GetHashCode());
                return hash;
            }
        }
    }

    internal sealed class LocalizationTarget : IEquatable<LocalizationTarget>
    {
        public string Namespace { get; }
        public string ClassName { get; }
        public string Accessibility { get; }
        public string SourceFile { get; }
        public string Scope { get; }
        public string KeyEnumName { get; }
        public bool ValidateSiblingFiles { get; }
        public string? InvalidReason { get; }

        public LocalizationTarget(
            string ns,
            string className,
            string accessibility,
            string sourceFile,
            string scope,
            string keyEnumName,
            bool validateSiblingFiles,
            string? invalidReason
        )
        {
            Namespace = ns;
            ClassName = className;
            Accessibility = accessibility;
            SourceFile = sourceFile;
            Scope = scope;
            KeyEnumName = keyEnumName;
            ValidateSiblingFiles = validateSiblingFiles;
            InvalidReason = invalidReason;
        }

        public bool Equals(LocalizationTarget? other)
        {
            if (other is null)
                return false;
            if (ReferenceEquals(this, other))
                return true;

            return string.Equals(Namespace, other.Namespace, StringComparison.Ordinal)
                && string.Equals(ClassName, other.ClassName, StringComparison.Ordinal)
                && string.Equals(Accessibility, other.Accessibility, StringComparison.Ordinal)
                && string.Equals(SourceFile, other.SourceFile, StringComparison.Ordinal)
                && string.Equals(Scope, other.Scope, StringComparison.Ordinal)
                && string.Equals(KeyEnumName, other.KeyEnumName, StringComparison.Ordinal)
                && ValidateSiblingFiles == other.ValidateSiblingFiles
                && string.Equals(InvalidReason, other.InvalidReason, StringComparison.Ordinal);
        }

        public override bool Equals(object? obj) =>
            obj is LocalizationTarget other && Equals(other);

        public override int GetHashCode()
        {
            unchecked
            {
                var hash = StringComparer.Ordinal.GetHashCode(Namespace);
                hash = (hash * 397) ^ StringComparer.Ordinal.GetHashCode(ClassName);
                hash = (hash * 397) ^ StringComparer.Ordinal.GetHashCode(Accessibility);
                hash = (hash * 397) ^ StringComparer.Ordinal.GetHashCode(SourceFile);
                hash = (hash * 397) ^ StringComparer.Ordinal.GetHashCode(Scope);
                hash = (hash * 397) ^ StringComparer.Ordinal.GetHashCode(KeyEnumName);
                hash = (hash * 397) ^ ValidateSiblingFiles.GetHashCode();
                hash =
                    (hash * 397)
                    ^ (
                        InvalidReason is null
                            ? 0
                            : StringComparer.Ordinal.GetHashCode(InvalidReason)
                    );
                return hash;
            }
        }
    }

    private sealed class ParsedJsonFile : IEquatable<ParsedJsonFile>
    {
        public string Path { get; }
        public bool Succeed { get; }
        public string? ErrorMessage { get; }
        public TextSpan ErrorSpan { get; }
        public LinePositionSpan ErrorLineSpan { get; }
        public EquatableArray<MinimalJsonFlattener.JsonEntry> Entries { get; }

        private ParsedJsonFile(
            string path,
            bool succeed,
            string? errorMessage,
            TextSpan errorSpan,
            LinePositionSpan errorLineSpan,
            EquatableArray<MinimalJsonFlattener.JsonEntry> entries
        )
        {
            Path = path;
            Succeed = succeed;
            ErrorMessage = errorMessage;
            ErrorSpan = errorSpan;
            ErrorLineSpan = errorLineSpan;
            Entries = entries;
        }

        public static ParsedJsonFile Create(string path, string content)
        {
            var parsed = MinimalJsonFlattener.Parse(content);
            var entries = parsed.Succeed
                ? new EquatableArray<MinimalJsonFlattener.JsonEntry>(
                    parsed.Entries.ToImmutableArray()
                )
                : new EquatableArray<MinimalJsonFlattener.JsonEntry>(
                    ImmutableArray<MinimalJsonFlattener.JsonEntry>.Empty
                );

            return new ParsedJsonFile(
                path,
                parsed.Succeed,
                parsed.ErrorMessage,
                parsed.ErrorSpan,
                parsed.ErrorLineSpan,
                entries
            );
        }

        public bool Equals(ParsedJsonFile? other)
        {
            if (other is null)
                return false;
            if (ReferenceEquals(this, other))
                return true;

            return string.Equals(Path, other.Path, StringComparison.Ordinal)
                && Succeed == other.Succeed
                && string.Equals(ErrorMessage, other.ErrorMessage, StringComparison.Ordinal)
                && ErrorSpan.Equals(other.ErrorSpan)
                && ErrorLineSpan.Equals(other.ErrorLineSpan)
                && Entries.Equals(other.Entries);
        }

        public override bool Equals(object? obj) => obj is ParsedJsonFile other && Equals(other);

        public override int GetHashCode()
        {
            unchecked
            {
                var hash = StringComparer.Ordinal.GetHashCode(Path);
                hash = (hash * 397) ^ Succeed.GetHashCode();
                hash =
                    (hash * 397)
                    ^ (ErrorMessage is null ? 0 : StringComparer.Ordinal.GetHashCode(ErrorMessage));
                hash = (hash * 397) ^ ErrorSpan.GetHashCode();
                hash = (hash * 397) ^ ErrorLineSpan.GetHashCode();
                hash = (hash * 397) ^ Entries.GetHashCode();
                return hash;
            }
        }
    }

    internal sealed class GeneratedItem
    {
        public string RawKey { get; }
        public string Identifier { get; }
        public string FormatSuffix { get; }
        public string DefaultValue { get; }
        public List<int> Placeholders { get; }

        public GeneratedItem(
            string rawKey,
            string identifier,
            string formatSuffix,
            string defaultValue,
            List<int> placeholders
        )
        {
            RawKey = rawKey;
            Identifier = identifier;
            FormatSuffix = formatSuffix;
            DefaultValue = defaultValue;
            Placeholders = placeholders;
        }
    }
}

using Microsoft.CodeAnalysis;

namespace HKW.Localization.SourceGenerator;

/// <summary>
/// 源生成器诊断描述符定义 (HKWLOC001~HKWLOC009)
/// </summary>
internal static class LocalizationDiagnostics
{
    public static readonly DiagnosticDescriptor InvalidJson = new(
        id: "HKWLOC001",
        title: "Invalid localization JSON",
        messageFormat: "Failed to parse localization JSON '{0}': {1}",
        category: "HKW.Localization",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor DuplicateIdentifier = new(
        id: "HKWLOC002",
        title: "Duplicate or reserved localization identifier",
        messageFormat: "Localization key '{0}' produces duplicate or reserved C# identifier '{1}'",
        category: "HKW.Localization",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor PlaceholderMismatch = new(
        id: "HKWLOC003",
        title: "Localization placeholder mismatch",
        messageFormat: "Key '{0}' in '{1}' has placeholders [{2}], which does not match primary language [{3}]",
        category: "HKW.Localization",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor MissingTranslationKey = new(
        id: "HKWLOC004",
        title: "Missing translation key in sibling language file",
        messageFormat: "Key '{0}' defined in primary language is missing in '{1}'",
        category: "HKW.Localization",
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor OrphanTranslationKey = new(
        id: "HKWLOC005",
        title: "Orphan translation key in sibling language file",
        messageFormat: "Key '{0}' in '{1}' does not exist in primary language file",
        category: "HKW.Localization",
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor PrimaryFileNotFound = new(
        id: "HKWLOC006",
        title: "Primary localization file not found",
        messageFormat: "Primary localization file '{0}' for class '{1}' was not found in AdditionalFiles",
        category: "HKW.Localization",
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor InvalidClassDeclaration = new(
        id: "HKWLOC007",
        title: "Invalid LocalizationClass declaration",
        messageFormat: "Class '{0}' marked with [LocalizationClass] is invalid: {1}",
        category: "HKW.Localization",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor InvalidPlaceholder = new(
        id: "HKWLOC008",
        title: "Invalid localization placeholder or template",
        messageFormat: "Key '{0}' in '{1}' has invalid placeholder or template syntax '{2}' (index must be in range [0, {3}])",
        category: "HKW.Localization",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor AmbiguousPrimaryFile = new(
        id: "HKWLOC009",
        title: "Ambiguous primary localization file match",
        messageFormat: "Primary localization file '{0}' for class '{1}' matched multiple AdditionalFiles: {2}",
        category: "HKW.Localization",
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor SparsePlaceholders = new(
        id: "HKWLOC010",
        title: "Sparse localization placeholder indexes",
        messageFormat: "Key '{0}' in '{1}' uses non-contiguous placeholder indexes [{2}], which may indicate a typo",
        category: "HKW.Localization",
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true
    );
}

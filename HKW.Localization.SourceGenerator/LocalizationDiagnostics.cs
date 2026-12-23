using Microsoft.CodeAnalysis;

namespace HKW.Localization.SourceGenerator;

/// <summary>
/// 源生成器诊断描述符定义
/// </summary>
internal static class LocalizationDiagnostics
{
    private const string Category = "HKW.Localization";

    public static readonly DiagnosticDescriptor InvalidJson = new(
        "HKWLOC0001",
        "Invalid localization JSON",
        "Failed to parse localization JSON '{0}': {1}",
        Category,
        DiagnosticSeverity.Error,
        true
    );

    public static readonly DiagnosticDescriptor DuplicateIdentifier = new(
        "HKWLOC0002",
        "Duplicate or reserved localization identifier",
        "Localization key '{0}' produces duplicate or reserved C# identifier '{1}'",
        Category,
        DiagnosticSeverity.Error,
        true
    );

    public static readonly DiagnosticDescriptor PlaceholderMismatch = new(
        "HKWLOC0003",
        "Localization placeholder mismatch",
        "Key '{0}' in '{1}' has placeholders [{2}], which does not match primary language [{3}]",
        Category,
        DiagnosticSeverity.Error,
        true
    );

    public static readonly DiagnosticDescriptor MissingTranslationKey = new(
        "HKWLOC0004",
        "Missing translation key in sibling language file",
        "Key '{0}' defined in primary language is missing in '{1}'",
        Category,
        DiagnosticSeverity.Warning,
        true
    );

    public static readonly DiagnosticDescriptor OrphanTranslationKey = new(
        "HKWLOC0005",
        "Orphan translation key in sibling language file",
        "Key '{0}' in '{1}' does not exist in primary language file",
        Category,
        DiagnosticSeverity.Warning,
        true
    );

    public static readonly DiagnosticDescriptor PrimaryFileNotFound = new(
        "HKWLOC0006",
        "Primary localization file not found",
        "Primary localization file '{0}' for class '{1}' was not found in AdditionalFiles",
        Category,
        DiagnosticSeverity.Warning,
        true
    );

    public static readonly DiagnosticDescriptor InvalidClassDeclaration = new(
        "HKWLOC0007",
        "Invalid LocalizationClass declaration",
        "Class '{0}' marked with [LocalizationClass] is invalid: {1}",
        Category,
        DiagnosticSeverity.Error,
        true
    );

    public static readonly DiagnosticDescriptor InvalidPlaceholder = new(
        "HKWLOC0008",
        "Invalid localization placeholder or template",
        "Key '{0}' in '{1}' has invalid placeholder or template syntax '{2}' (index must be in range [0, {3}])",
        Category,
        DiagnosticSeverity.Error,
        true
    );

    public static readonly DiagnosticDescriptor AmbiguousPrimaryFile = new(
        "HKWLOC0009",
        "Ambiguous primary localization file match",
        "Primary localization file '{0}' for class '{1}' matched multiple AdditionalFiles: {2}",
        Category,
        DiagnosticSeverity.Warning,
        true
    );

    public static readonly DiagnosticDescriptor SparsePlaceholders = new(
        "HKWLOC0010",
        "Sparse localization placeholder indexes",
        "Key '{0}' in '{1}' uses non-contiguous placeholder indexes [{2}], which may indicate a typo",
        Category,
        DiagnosticSeverity.Warning,
        true
    );
}

using System.Collections.Immutable;
using HKW.SourceGeneratorUtils;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;

namespace HKW.Localization.SourceGenerator;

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

    public override int GetHashCode() =>
        HashCodeHelper.Combine(StringComparer.Ordinal.GetHashCode(FilePath), TextSpan, LineSpan);
}

internal sealed class LocalizationTargetWithLocation : IEquatable<LocalizationTargetWithLocation>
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

    public override int GetHashCode() => HashCodeHelper.Combine(Target, Location);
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
    public bool SupportsNullableAnnotations { get; }
    public bool SupportsModuleInitializer { get; }
    public string? InvalidReason { get; }

    public LocalizationTarget(
        string ns,
        string className,
        string accessibility,
        string sourceFile,
        string scope,
        string keyEnumName,
        bool validateSiblingFiles,
        bool supportsNullableAnnotations,
        bool supportsModuleInitializer,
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
        SupportsNullableAnnotations = supportsNullableAnnotations;
        SupportsModuleInitializer = supportsModuleInitializer;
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
            && SupportsNullableAnnotations == other.SupportsNullableAnnotations
            && SupportsModuleInitializer == other.SupportsModuleInitializer
            && string.Equals(InvalidReason, other.InvalidReason, StringComparison.Ordinal);
    }

    public override bool Equals(object? obj) => obj is LocalizationTarget other && Equals(other);

    public override int GetHashCode() =>
        HashCodeHelper.Combine(
            HashCodeHelper.Combine(
                StringComparer.Ordinal.GetHashCode(Namespace),
                StringComparer.Ordinal.GetHashCode(ClassName),
                StringComparer.Ordinal.GetHashCode(Accessibility),
                StringComparer.Ordinal.GetHashCode(SourceFile)
            ),
            HashCodeHelper.Combine(
                StringComparer.Ordinal.GetHashCode(Scope),
                StringComparer.Ordinal.GetHashCode(KeyEnumName),
                ValidateSiblingFiles,
                SupportsNullableAnnotations,
                SupportsModuleInitializer,
                InvalidReason is null ? 0 : StringComparer.Ordinal.GetHashCode(InvalidReason)
            )
        );
}

internal sealed class ParsedJsonFile : IEquatable<ParsedJsonFile>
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
            ? new EquatableArray<MinimalJsonFlattener.JsonEntry>(parsed.Entries.ToImmutableArray())
            : EquatableArray<MinimalJsonFlattener.JsonEntry>.Empty;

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

    public override int GetHashCode() =>
        HashCodeHelper.Combine(
            StringComparer.Ordinal.GetHashCode(Path),
            Succeed,
            ErrorMessage is null ? 0 : StringComparer.Ordinal.GetHashCode(ErrorMessage),
            ErrorSpan,
            ErrorLineSpan,
            Entries
        );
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

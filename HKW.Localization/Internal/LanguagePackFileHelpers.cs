using System.Text;

namespace HKW.Localization.Internal;

/// <summary>
/// 语言包解析器扩展名规范化与文件读取辅助方法
/// </summary>
internal static class LanguagePackFileHelpers
{
    public static string[] NormalizeExtensions(
        ILanguagePackParser parser,
        string parserParameterName
    )
    {
        if (parser is null)
            throw new ArgumentNullException(parserParameterName);

        var rawExtensions = parser.FileExtensions;
        if (rawExtensions is null || rawExtensions.Count == 0)
            throw new ArgumentException(
                "Language pack parser must declare at least one file extension.",
                parserParameterName
            );

        var unique = new List<string>(rawExtensions.Count);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < rawExtensions.Count; i++)
        {
            var raw = rawExtensions[i];
            if (string.IsNullOrWhiteSpace(raw))
                throw new ArgumentException(
                    "Language pack parser file extension cannot be null or whitespace.",
                    parserParameterName
                );

            var trimmed = raw!.Trim();
            while (trimmed.StartsWith("*", StringComparison.Ordinal))
                trimmed = trimmed.Substring(1);

            if (trimmed.StartsWith(".", StringComparison.Ordinal) is false)
                trimmed = "." + trimmed;

            if (trimmed.Length <= 1)
                throw new ArgumentException(
                    $"Invalid language pack parser file extension '{raw}'.",
                    parserParameterName
                );

            if (seen.Add(trimmed))
                unique.Add(trimmed);
        }

        // 按长度降序排列, 以便复合扩展名 (如 ".lang.toml") 优先于短后缀匹配并准确剥离
        unique.Sort(
            static (a, b) =>
            {
                var lenCompare = b.Length.CompareTo(a.Length);
                return lenCompare != 0
                    ? lenCompare
                    : StringComparer.OrdinalIgnoreCase.Compare(a, b);
            }
        );
        return unique.ToArray();
    }

    public static bool TryMatchExtension(
        string? name,
        string[] normalizedExtensions,
        out string matchedExtension
    )
    {
        if (string.IsNullOrEmpty(name) is false)
        {
            var nonNullName = name!;
            for (var i = 0; i < normalizedExtensions.Length; i++)
            {
                var ext = normalizedExtensions[i];
                if (
                    nonNullName.Length > ext.Length
                    && nonNullName.EndsWith(ext, StringComparison.OrdinalIgnoreCase)
                )
                {
                    matchedExtension = ext;
                    return true;
                }
            }
        }

        matchedExtension = string.Empty;
        return false;
    }

    public static bool HasMatchingExtension(string? name, string[] normalizedExtensions) =>
        TryMatchExtension(name, normalizedExtensions, out _);

    public static string ExtractFallbackCultureFromPath(
        string filePath,
        string[] normalizedExtensions
    )
    {
        var fileName = Path.GetFileName(filePath);
        if (TryMatchExtension(fileName, normalizedExtensions, out var matchedExt))
            return fileName.Substring(0, fileName.Length - matchedExt.Length);

        var withoutExt = Path.GetFileNameWithoutExtension(filePath);
        return string.IsNullOrWhiteSpace(withoutExt) is false ? withoutExt : fileName;
    }

    public static string ExtractFallbackCultureFromResourceName(
        string resourceName,
        string matchedExtension
    )
    {
        var withoutExt = resourceName.Substring(0, resourceName.Length - matchedExtension.Length);
        var lastDot = withoutExt.LastIndexOf('.');
        return lastDot >= 0 ? withoutExt.Substring(lastDot + 1) : withoutExt;
    }

    public static string ReadAllTextWithRetry(string path)
    {
        const int maxAttempts = 4;
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                using var stream = new FileStream(
                    path,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete
                );
                using var reader = new StreamReader(
                    stream,
                    Encoding.UTF8,
                    detectEncodingFromByteOrderMarks: true
                );
                return reader.ReadToEnd();
            }
            catch (IOException) when (attempt + 1 < maxAttempts)
            {
                Thread.Sleep(25 * (attempt + 1));
            }
        }
    }

    public static string NormalizeFullPathOrFallback(string path)
    {
        try
        {
            return Path.GetFullPath(path);
        }
        catch
        {
            return path;
        }
    }
}

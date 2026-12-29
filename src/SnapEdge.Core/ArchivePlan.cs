using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace SnapEdge.Core;

public enum ArchiveLayout { Flat, Game, Date, GameDate }

/// <summary>All naming inputs are values frozen at press time. Preview performs no file I/O.</summary>
public sealed partial record ArchivePlan(string Root, ArchiveLayout Layout, string FileNameTemplate,
    string Game, string Exe, string? GameFolder = null)
{
    public const string DefaultTemplate = "SnapEdge_{date}_{time}_{ms}";
    public const string Unknown = "未识别窗口";
    private static readonly char[] Invalid = Path.GetInvalidFileNameChars();

    [GeneratedRegex(@"\{([^{}]*)\}", RegexOptions.CultureInvariant)]
    private static partial Regex Placeholder();

    [GeneratedRegex(@"^(CON|PRN|AUX|NUL|CLOCK\$|CONIN\$|CONOUT\$|COM[0-9¹²³]|LPT[0-9¹²³]) *(?:\.|$)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Device();

    public static void ValidateTemplate(string template)
    {
        if (string.IsNullOrWhiteSpace(template) || string.IsNullOrEmpty(StripExtension(template).Trim(' ', '.')))
            throw new ArgumentException("请输入文件名模板，扩展名由程序补齐。");
        if (template.Length > 512)
            throw new ArgumentException("文件名模板最多 512 个字符。");
        if (template.IndexOfAny(Invalid) >= 0 || template.Any(char.IsControl) || template.Contains(".."))
            throw new ArgumentException("模板只能生成文件名，请移除路径、连续两点或非法字符。");
        var rest = Placeholder().Replace(template, match => match.Groups[1].Value switch
        {
            "game" or "exe" or "date" or "time" or "ms" => "",
            _ => throw new ArgumentException($"不支持占位符 {match.Value}。"),
        });
        if (rest.Contains('{') || rest.Contains('}'))
            throw new ArgumentException("占位符需要成对的花括号，例如 {game}。");
    }

    public string Preview(DateTimeOffset time)
    {
        ValidateTemplate(FileNameTemplate);
        if (string.IsNullOrWhiteSpace(Root) || !Path.IsPathFullyQualified(Root) ||
            Root.StartsWith(@"\\.\") || Root.StartsWith(@"\\?\"))
            throw new ArgumentException("请选择完整的保存目录。");
        if (!Enum.IsDefined(Layout))
            throw new ArgumentException("请选择有效的归档方式。");
        var root = Path.GetFullPath(Root);
        var directory = root;
        if (Layout is ArchiveLayout.Game or ArchiveLayout.GameDate)
            directory = Path.Combine(directory, SafeName(GameFolder ?? Game, 120));
        if (Layout is ArchiveLayout.Date or ArchiveLayout.GameDate)
            directory = Path.Combine(directory, time.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));

        var stem = Placeholder().Replace(StripExtension(FileNameTemplate), match => match.Groups[1].Value switch
        {
            "game" => SafeName(Game, 96),
            "exe" => SafeName(Exe, 96),
            "date" => time.ToString("yyyyMMdd", CultureInfo.InvariantCulture),
            "time" => time.ToString("HHmmss", CultureInfo.InvariantCulture),
            "ms" => time.ToString("fff", CultureInfo.InvariantCulture),
            _ => throw new ArgumentException($"不支持占位符 {match.Value}。"),
        });
        var path = Path.GetFullPath(Path.Combine(directory, SafeName(stem, 200) + ".png"));
        var relative = Path.GetRelativePath(root, path);
        if (Path.IsPathRooted(relative) || relative == ".." || relative.StartsWith(".." + Path.DirectorySeparatorChar))
            throw new ArgumentException("生成的路径超出保存目录。");
        return path;
    }

    private static string StripExtension(string template)
    {
        template = template.Trim();
        while (template.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
            template = template[..^4].TrimEnd();
        return template;
    }

    private static string SafeName(string name, int limit)
    {
        var result = new StringBuilder();
        foreach (var rune in name.EnumerateRunes())
        {
            // Leave one UTF-16 unit free for a possible device-name prefix.
            if (result.Length + rune.Utf16SequenceLength >= limit)
                break;
            if (Rune.IsControl(rune) || (rune.IsAscii && Invalid.Contains((char)rune.Value)))
                result.Append('_');
            else
                result.Append(rune.ToString());
        }
        var value = result.ToString().Trim().TrimEnd('.', ' ');
        if (value.Length == 0)
            return Unknown;
        return Device().IsMatch(value) ? "_" + value : value;
    }

    // Unconfigured processes get a deterministic suffix without persisting any history.
    internal static string Distinguish(string name, string path)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(path.ToUpperInvariant()));
        return $"{SafeName(name, 96)}~{Convert.ToHexString(bytes.AsSpan(0, 6))}";
    }

    // Reserve existing assignments before allocating a new one. Deleting the first of two
    // profiles with the same label must not move subsequent screenshots of the other game.
    internal static Dictionary<GameProfile, string> AssignFolders(List<GameProfile> profiles)
    {
        var labels = profiles.ToDictionary(p => p, p => SafeName(string.IsNullOrWhiteSpace(p.DisplayName)
            ? Path.GetFileNameWithoutExtension(p.ExecutablePath) : p.DisplayName, 96));
        var assignments = new Dictionary<GameProfile, string>();
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Unknown };
        foreach (var (p, label) in labels)
        {
            if (p.AssignedFolder is { } prior &&
                (prior == label || prior == Distinguish(label, p.ExecutablePath)) && used.Add(prior))
                assignments[p] = prior;
        }
        foreach (var (p, label) in labels)
        {
            if (assignments.ContainsKey(p))
                continue;
            var candidate = label;
            if (!used.Add(candidate))
            {
                var unique = Distinguish(label, p.ExecutablePath);
                candidate = unique;
                for (var n = 2; !used.Add(candidate); n++)
                    candidate = $"{unique}-{n}";
            }
            assignments[p] = candidate;
        }
        return assignments;
    }
}

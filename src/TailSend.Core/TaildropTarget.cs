using System.Net;

namespace TailSend.Core;

public enum TaildropAvailability
{
    Online,
    Offline,
    Unknown
}

public sealed record TaildropTarget(
    string Address,
    string Name,
    TaildropAvailability Availability,
    string Detail = "")
{
    public string DisplayName => Availability switch
    {
        TaildropAvailability.Offline => $"{Name} (офлайн)",
        TaildropAvailability.Unknown => $"{Name} (статус неизвестен)",
        _ => Name
    };

    /// <summary>
    /// Возвращает аргумент для tailscale file cp: IPv4 с двоеточием,
    /// IPv6 в квадратных скобках с двоеточием.
    /// </summary>
    public string ToCliArgument()
    {
        var address = Address.Trim();
        if (address.Length == 0)
        {
            throw new ArgumentException("Адрес устройства не может быть пустым.", nameof(Address));
        }

        if (address.StartsWith('[') && address.EndsWith(']'))
        {
            return address + ":";
        }

        return address.Contains(':') ? $"[{address}]:" : address + ":";
    }

    public override string ToString() => DisplayName;
}

public static class TaildropTargetParser
{
    /// <summary>
    /// Разбирает вывод "tailscale file cp --targets".
    /// Формат строки: IP&lt;TAB&gt;имя[&lt;TAB&gt;offline|unknown-status; last seen …].
    /// </summary>
    public static IReadOnlyList<TaildropTarget> Parse(string output)
    {
        var targets = new List<TaildropTarget>();

        using var reader = new StringReader(output ?? string.Empty);
        while (reader.ReadLine() is { } rawLine)
        {
            var line = rawLine.TrimEnd('\r');
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            var columns = line.Split('\t');
            if (columns.Length < 2)
            {
                continue;
            }

            var address = columns[0].Trim();
            var name = columns[1].Trim();
            if (name.Length == 0 || !IPAddress.TryParse(address, out _))
            {
                continue;
            }

            var detail = columns.Length > 2 ? string.Join("\t", columns.Skip(2)).Trim() : string.Empty;
            var availability = TaildropAvailability.Online;
            if (detail.StartsWith("offline", StringComparison.OrdinalIgnoreCase))
            {
                availability = TaildropAvailability.Offline;
            }
            else if (detail.StartsWith("unknown-status", StringComparison.OrdinalIgnoreCase))
            {
                availability = TaildropAvailability.Unknown;
            }

            targets.Add(new TaildropTarget(address, name, availability, detail));
        }

        return targets
            .OrderBy(target => AvailabilityRank(target.Availability))
            .ThenBy(target => target.Name, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(target => target.Address, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static int AvailabilityRank(TaildropAvailability availability) => availability switch
    {
        TaildropAvailability.Online => 0,
        TaildropAvailability.Unknown => 1,
        _ => 2
    };
}

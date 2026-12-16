using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using SwitchVisualMap.Models;

namespace SwitchVisualMap.Services;

/// <summary>Arranges parsed interfaces into a front panel: stack members, copper jacks and uplink cages.</summary>
public static class FaceplateBuilder
{
    private const int ColumnsPerGroup = 6;

    private static readonly Regex NameRegex = new(@"^(?<kind>[A-Za-z\-]+)\s*(?<path>\d+(?:/\d+)*)$", RegexOptions.Compiled);

    private sealed record Parsed(PortInfo Port, int Member, int Module, int Number, bool IsUplink);

    public static List<FaceplateUnit> Build(IReadOnlyCollection<PortInfo> ports)
    {
        bool hasFastEthernet = ports.Any(p => p.PortName.StartsWith("Fa", StringComparison.OrdinalIgnoreCase));
        var parsed = ports.Select(p => Parse(p, hasFastEthernet)).ToList();

        var units = new List<FaceplateUnit>();
        var members = parsed.GroupBy(p => p.Member).OrderBy(g => g.Key).ToList();

        foreach (var member in members)
        {
            var copper = member.Where(p => !p.IsUplink).OrderBy(p => p.Number).ToList();
            var uplinks = member.Where(p => p.IsUplink).OrderBy(p => p.Port.PortName, NaturalComparer.Instance).ToList();

            foreach (var p in copper)
            {
                p.Port.IsSfp = false;
                p.Port.FaceLabel = p.Number.ToString();
            }
            foreach (var p in uplinks)
            {
                p.Port.IsSfp = true;
                // Module uplinks (x/1/1) restart at 1, so mark them "S1" to tell them from jack 1
                p.Port.FaceLabel = p.Module > 0 ? "S" + p.Number : p.Port.ShortPortName;
            }

            var groups = copper
                .GroupBy(p => (p.Number - 1) / 2)                       // column: 1+2, 3+4, ...
                .OrderBy(c => c.Key)
                .GroupBy(c => c.Key / ColumnsPerGroup)
                .Select(g => new FaceplateGroup(g
                    .Select(c => new FaceplateColumn(c.Select(p => p.Port).ToList()))
                    .ToList()))
                .ToList();

            var uplinkColumns = uplinks
                .Select((p, i) => (p.Port, Column: i / 2))
                .GroupBy(p => p.Column)
                .Select(c => new FaceplateColumn(c.Select(p => p.Port).ToList()))
                .ToList();

            units.Add(new FaceplateUnit(members.Count > 1 ? $"Switch {member.Key}" : "", groups, uplinkColumns));
        }

        return units;
    }

    private static Parsed Parse(PortInfo port, bool hasFastEthernet)
    {
        var match = NameRegex.Match(port.PortName.Trim());
        if (!match.Success)
            return new Parsed(port, 1, 0, port.PortNumber, true);

        string kind = match.Groups["kind"].Value.ToLowerInvariant();
        int[] path = match.Groups["path"].Value.Split('/').Select(int.Parse).ToArray();

        int member = path.Length == 3 ? Math.Max(1, path[0]) : 1;
        int module = path.Length == 3 ? path[1] : 0;
        int number = path[^1];

        string type = port.Type ?? "";
        bool opticalType = type.Contains("SFP", StringComparison.OrdinalIgnoreCase)
            || type.Contains("BaseSX", StringComparison.OrdinalIgnoreCase)
            || type.Contains("BaseLX", StringComparison.OrdinalIgnoreCase)
            || type.Contains("Not Present", StringComparison.OrdinalIgnoreCase);

        bool uplink = number == 0
            || module > 0
            || opticalType
            || kind.StartsWith("te") || kind.StartsWith("tw") || kind.StartsWith("fo") || kind.StartsWith("po")
            || (hasFastEthernet && kind.StartsWith("gi"));

        return new Parsed(port, member, module, number, uplink);
    }
}

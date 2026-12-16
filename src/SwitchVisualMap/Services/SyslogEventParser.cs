using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;

namespace SwitchVisualMap.Services;

public enum SyslogEventKind
{
    LinkUp,
    LinkDown,
    LoopbackDetected,
    LoopbackCleared
}

public readonly record struct SyslogEvent(SyslogEventKind Kind, string Port);

/// <summary>
/// Extracts link/loopback events from the raw serial stream. Serial data arrives in arbitrary chunks,
/// so a syslog line can be split across reads; this buffers input and only inspects complete lines.
/// </summary>
public class SyslogEventParser
{
    // Cisco IOS:  %LINK-3-UPDOWN: Interface GigabitEthernet1/0/5, changed state to up
    private static readonly Regex CiscoLinkRegex = new(
        @"%LINK-3-UPDOWN:\s*Interface\s+(?<port>[A-Za-z0-9/.-]+),\s+changed\s+state\s+to\s+(?<state>up|down)\b",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    // Dell PowerConnect:  %LINK-I-Up:  gi1/0/5   /   %LINK-W-Down:  gi1/0/5
    private static readonly Regex DellLinkRegex = new(
        @"%LINK-[A-Z]-(?<state>Up|Down):\s*(?<port>[A-Za-z0-9/.-]+)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex LoopbackDetectedRegex = new(
        @"loopback.*?(?:detected|error).*?(?<port>(?:Fa|Gi|Te|Eth|Po|FastEthernet|GigabitEthernet|TenGigabitEthernet)[0-9/.-]+)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex LoopbackClearedRegex = new(
        @"loopback.*?cleared.*?(?<port>(?:Fa|Gi|Te|Eth|Po|FastEthernet|GigabitEthernet|TenGigabitEthernet)[0-9/.-]+)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    // Guards against unbounded growth if the device never sends a line terminator
    private const int MaxPendingChars = 4096;

    private readonly StringBuilder _pending = new();
    private readonly object _lock = new();

    /// <summary>Feeds a chunk of serial data and returns events found on lines completed by it.</summary>
    /// <param name="linkActivity">True if any completed line was a link/line-protocol message (even if not parsed into an event).</param>
    public List<SyslogEvent> Feed(string chunk, out bool linkActivity)
    {
        var events = new List<SyslogEvent>();
        linkActivity = false;
        if (string.IsNullOrEmpty(chunk))
            return events;

        lock (_lock)
        {
            _pending.Append(chunk);

            string text = _pending.ToString();
            int lastBreak = text.LastIndexOfAny(new[] { '\r', '\n' });
            if (lastBreak < 0)
            {
                if (_pending.Length > MaxPendingChars)
                    _pending.Clear();
                return events;
            }

            string complete = text.Substring(0, lastBreak + 1);
            _pending.Clear();
            _pending.Append(text, lastBreak + 1, text.Length - lastBreak - 1);

            foreach (var line in complete.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                if (line.Contains("%LINK-", StringComparison.Ordinal) || line.Contains("%LINEPROTO-", StringComparison.Ordinal))
                    linkActivity = true;

                ParseLine(line, events);
            }
        }

        return events;
    }

    private static void ParseLine(string line, List<SyslogEvent> events)
    {
        var m = CiscoLinkRegex.Match(line);
        if (!m.Success)
            m = DellLinkRegex.Match(line);

        if (m.Success)
        {
            bool up = m.Groups["state"].Value.Equals("up", StringComparison.OrdinalIgnoreCase);
            events.Add(new SyslogEvent(up ? SyslogEventKind.LinkUp : SyslogEventKind.LinkDown, m.Groups["port"].Value));
        }

        m = LoopbackDetectedRegex.Match(line);
        if (m.Success)
            events.Add(new SyslogEvent(SyslogEventKind.LoopbackDetected, m.Groups["port"].Value));

        m = LoopbackClearedRegex.Match(line);
        if (m.Success)
            events.Add(new SyslogEvent(SyslogEventKind.LoopbackCleared, m.Groups["port"].Value));
    }
}

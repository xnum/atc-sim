using System.Globalization;
using System.Text.RegularExpressions;
using AtcSim.Sim.Data;

namespace AtcSim.Sim;

/// <summary>
/// 生活感的非例行通話（docs/design.md「生活感的通話」）：每種的文字在 data/chatter.json，這裡決定什麼時候能講、文字裡的 {…} 填什麼。
/// 只是對話：不改飛行、不扣分；要求類的（<see cref="ChatterEvent.ApprovedBy"/>）批准就是平常的指令。
/// </summary>
public static class Chatter
{
    private static readonly Regex Placeholder = new(@"\{(\w+)\}", RegexOptions.Compiled);

    /// <summary>沒有落地順序的階段不能用 {number}、{miles}；其他每段都填得出來。</summary>
    private static readonly HashSet<string> Everywhere = new(StringComparer.Ordinal)
    {
        "callsign", "facility", "runway", "altitude", "qnh", "qnhWrong", "wind", "atis",
    };

    /// <summary>飛行員講完，管制員多久沒回就算了（飛行員不再等，標籤上的「待回」拿掉）。</summary>
    public const double AnswerWaitSec = 120;

    /// <summary>兩次閒聊至少隔這麼久，不同飛機也一樣：頻率上不會一句接一句都是閒話。</summary>
    public const double MinGapSec = 90;

    internal static IEnumerable<string> Placeholders(string text) => Placeholder.Matches(text).Select(m => m.Groups[1].Value);

    internal static bool Known(string placeholder, ChatterPhase phase) =>
        Everywhere.Contains(placeholder) || (placeholder is "number" or "miles" && phase is ChatterPhase.Descent or ChatterPhase.Final);

    /// <summary>這架現在在不在這種通話講的那一段。</summary>
    public static bool InPhase(ChatterPhase phase, Aircraft a, Runway? runway)
    {
        if (a.HandedOff || a.Emergency is not null)
        {
            return false;
        }

        return phase switch
        {
            ChatterPhase.Descent => !a.IsDeparture && a.Phase == FlightPhase.Airborne && !a.LocalizerCaptured && a.ApproachRunway is null,
            ChatterPhase.Final => !a.IsDeparture && a.Phase == FlightPhase.Airborne && a.LocalizerCaptured && a.LandingCleared
                && a.ApproachRunway is { } rwy && Ils.AlongTrackNm(rwy, a.Position) > 2,
            ChatterPhase.Rollout => a.Phase == FlightPhase.Rollout,
            ChatterPhase.HoldingPoint => a.IsDeparture && a.Phase == FlightPhase.Holding,
            ChatterPhase.Climb => a.IsDeparture && a.Phase == FlightPhase.Airborne && a.AltitudeFt > (runway?.ElevationFt ?? 0) + 2000,
            _ => false,
        };
    }

    /// <summary>把 {callsign}、{qnh} 之類換成這一刻的值。</summary>
    internal static string Fill(string template, Aircraft a, PilotEnvironment env, long tick)
    {
        double now = tick * World.TickSeconds;
        var atis = env.Weather?.Atis(now);
        return Placeholder.Replace(template, m => m.Groups[1].Value switch
        {
            "callsign" => a.SpokenCallsign,
            "facility" => env.Facility,
            "runway" => (a.ApproachRunway ?? a.DepartureRunway ?? env.Runway(null))?.Id ?? "",
            "altitude" => (Math.Round(a.AltitudeFt / 100) * 100).ToString("0", CultureInfo.InvariantCulture) + " feet",
            "qnh" => atis?.Qnh.ToString(CultureInfo.InvariantCulture) ?? "",
            "qnhWrong" => atis is null ? "" : (atis.Qnh - 1).ToString(CultureInfo.InvariantCulture), // 還用著上一份 ATIS 的數字
            "wind" => env.Weather?.WindNow(now).Spoken ?? "wind calm",
            "atis" => atis is null ? "" : Phonetic.Of(atis.Letter),
            "number" => (env.LandingNumber?.Invoke(a) ?? 1).ToString(CultureInfo.InvariantCulture),
            "miles" => (a.ApproachRunway ?? env.Runway(null)) is { } rwy
                ? Math.Round(Vec2.Distance(a.Position, rwy.Threshold)).ToString("0", CultureInfo.InvariantCulture)
                : "",
            var other => throw new InvalidOperationException($"Unknown chatter placeholder {{{other}}}"),
        });
    }

    /// <summary>這一句指令有沒有批准這個要求：給了要求的那一種指令。</summary>
    internal static bool Approves(ChatterApproval approval, LateralClearance? lateral, double? altitude) => approval switch
    {
        ChatterApproval.Heading => lateral is HeadingClearance,
        ChatterApproval.Altitude => altitude is not null,
        ChatterApproval.Orbit => lateral is OrbitClearance,
        _ => false,
    };
}

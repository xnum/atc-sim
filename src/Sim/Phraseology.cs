using System.Globalization;

namespace AtcSim.Sim;

/// <summary>
/// 把指令寫成標準無線電用語，給字幕（之後也給語音）用。
/// 字幕只是輔助，實際狀態以面板與標籤上的動畫為準。
/// </summary>
internal static class Phraseology
{
    public static string Instruction(Aircraft aircraft, LateralClearance? lateral, double? altitudeFt, double? speedKt)
    {
        var parts = new List<string> { aircraft.Callsign };
        switch (lateral)
        {
            case HeadingClearance h:
                parts.Add(TurnDirectionOf(aircraft, h) switch
                {
                    TurnDirection.Left => $"turn left heading {Hdg(h.HeadingDeg)}",
                    TurnDirection.Right => $"turn right heading {Hdg(h.HeadingDeg)}",
                    _ => $"fly heading {Hdg(h.HeadingDeg)}",
                });
                break;
            case DirectClearance d:
                parts.Add($"proceed direct {d.Fix}");
                break;
            case OwnNavigationClearance o:
                parts.Add($"resume own navigation direct {o.Fix}, descend via the arrival");
                break;
        }

        if (altitudeFt is { } alt)
        {
            parts.Add(alt < aircraft.AltitudeFt - 50 ? $"descend and maintain {Ft(alt)}"
                : alt > aircraft.AltitudeFt + 50 ? $"climb and maintain {Ft(alt)}"
                : $"maintain {Ft(alt)}");
        }

        if (speedKt is { } spd)
        {
            parts.Add(spd < aircraft.IasKt - 2 ? $"reduce speed {spd:0} knots"
                : spd > aircraft.IasKt + 2 ? $"increase speed {spd:0} knots"
                : $"maintain {spd:0} knots");
        }

        return string.Join(", ", parts);
    }

    public static string Readback(Aircraft aircraft, LateralClearance? lateral, double? altitudeFt, double? speedKt, double? unableSpeedKt)
    {
        var parts = new List<string>();
        switch (lateral)
        {
            case HeadingClearance h:
                parts.Add(TurnDirectionOf(aircraft, h) switch
                {
                    TurnDirection.Left => $"left heading {Hdg(h.HeadingDeg)}",
                    TurnDirection.Right => $"right heading {Hdg(h.HeadingDeg)}",
                    _ => $"heading {Hdg(h.HeadingDeg)}",
                });
                break;
            case DirectClearance d:
                parts.Add($"direct {d.Fix}");
                break;
            case OwnNavigationClearance o:
                parts.Add($"own navigation direct {o.Fix}, descend via");
                break;
        }

        if (altitudeFt is { } alt)
        {
            parts.Add($"maintain {Ft(alt)}");
        }

        if (speedKt is { } spd)
        {
            parts.Add($"speed {spd:0}");
        }

        if (unableSpeedKt is { } unable)
        {
            parts.Add($"unable speed {unable:0}");
        }

        parts.Add(aircraft.Callsign);
        string text = string.Join(", ", parts);
        return char.ToUpperInvariant(text[0]) + text[1..];
    }

    public static string SayAgain(Aircraft aircraft) => $"Say again, {aircraft.Callsign}";

    private static TurnDirection? TurnDirectionOf(Aircraft aircraft, HeadingClearance h)
    {
        if (h.Turn is { } forced)
        {
            return forced;
        }

        double delta = Heading.ShortestDelta(aircraft.HeadingDeg, h.HeadingDeg);
        return Math.Abs(delta) < 3 ? null : delta > 0 ? TurnDirection.Right : TurnDirection.Left;
    }

    private static string Hdg(double deg)
    {
        int h = (int)Math.Round(deg) % 360;
        return (h == 0 ? 360 : h).ToString("000", CultureInfo.InvariantCulture);
    }

    private static string Ft(double ft) => ft.ToString("0", CultureInfo.InvariantCulture);
}

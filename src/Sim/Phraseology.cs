using System.Globalization;

namespace AtcSim.Sim;

/// <summary>
/// 把指令寫成標準無線電用語，給字幕（之後也給語音）用。
/// 字幕只是輔助，實際狀態以面板與標籤上的動畫為準。
/// </summary>
internal static class Phraseology
{
    /// <summary>一句通話的內容，沒說的欄位為 null。</summary>
    /// <summary>
    /// RadarContact 是進近的名字（Kestrel）：這句是對報到的回應，呼號後面加「Kestrel Approach, radar contact」，最後給 Qnh。
    /// Wind 是塔台當下的風，落地、起飛許可和 continue approach 時講；Number 是落地順序，continue approach 時第 2 架以後講。
    /// SpeedUntilNm 是速度要守到五邊幾海浬（「160 knots until 4 miles final」），平常的 5 海浬不講。
    /// </summary>
    public sealed record Content(
        LateralClearance? Lateral, double? AltitudeFt, double? SpeedKt, string? Approach, LandingClearance? Landing, GroundClearance? Ground = null,
        string? RadarContact = null, string? Wind = null, int? Number = null, int? Qnh = null, double? SpeedUntilNm = null,
        string? Traffic = null);

    public static string Instruction(Aircraft aircraft, Content content)
    {
        var (lateral, altitudeFt, speedKt, approach, landing, ground, radarContact, wind, number, qnh, speedUntilNm, traffic) = content;
        var parts = new List<string> { aircraft.SpokenCallsign };
        if (radarContact is not null)
        {
            parts.Add($"{radarContact} Approach, radar contact");
        }

        string rwy = aircraft.DepartureRunway?.Id ?? "";
        switch (ground)
        {
            case GroundClearance.LineUpAndWait:
                parts.Add($"runway {rwy}, line up and wait");
                break;
            case GroundClearance.Takeoff:
                // 風放在許可後面，照羽田塔台的順序（「RUNWAY 34R cleared to land wind 310/8」）。
                parts.Add($"runway {rwy}, cleared for takeoff");
                if (wind is not null)
                {
                    parts.Add(wind);
                }

                break;
            case GroundClearance.CancelTakeoff:
                parts.Add("hold position, cancel takeoff clearance");
                break;
            case GroundClearance.LineUpBehind:
                // 條件放前面、句尾再說一次 behind（ICAO PANS-ATM 的條件式許可；蘇黎世「behind Lufthansa line up runway 28 behind」）。
                parts.Add($"behind landing {traffic}, line up and wait runway {rwy} behind");
                break;
        }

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
            case HoldClearance hold:
                parts.Add($"hold at {hold.Fix}, inbound course {Hdg(hold.InboundDeg)}, right turns");
                break;
            case OwnNavigationClearance o:
                parts.Add($"resume own navigation direct {o.Fix}, descend via the arrival");
                break;
            case GoAroundClearance:
                parts.Add("go around");
                break;
        }

        // 和進場許可同一句時，高度講成「保持到截獲 localizer」，速度放在許可後面，
        // 照真實的順序：航向、高度 until established、cleared ILS、速度（見 docs/transcript-research.md）。
        string until = approach is not null ? UntilEstablished : "";
        if (altitudeFt is { } alt)
        {
            parts.Add((alt < aircraft.AltitudeFt - 50 ? $"descend and maintain {Ft(alt)}"
                : alt > aircraft.AltitudeFt + 50 ? $"climb and maintain {Ft(alt)}"
                : $"maintain {Ft(alt)}") + until);
        }

        string? speed = speedKt is { } spd
            ? spd < aircraft.IasKt - 2 ? $"reduce speed {spd:0} knots"
                : spd > aircraft.IasKt + 2 ? $"increase speed {spd:0} knots"
                : $"maintain {spd:0} knots"
            : null;
        if (speed is not null && speedUntilNm is { } untilNm)
        {
            speed += $" until {untilNm:0} miles final";
        }

        if (speed is not null && approach is null)
        {
            parts.Add(speed);
        }

        if (approach is not null)
        {
            parts.Add($"cleared ILS approach runway {approach}");
            if (speed is not null)
            {
                parts.Add(speed);
            }
        }

        if (landing is not null)
        {
            if (!landing.Cleared && number is >= 2)
            {
                parts.Add($"number {number}"); // 羽田：「JAL166 Tokyo TOWER, No.2, RUNWAY 34R continue approach」
            }

            parts.Add(landing.Cleared ? $"runway {landing.Runway}, cleared to land" : $"runway {landing.Runway}, continue approach");
            if (wind is not null)
            {
                parts.Add(wind);
            }
        }

        if (qnh is not null)
        {
            parts.Add($"QNH {qnh}");
        }

        return string.Join(", ", parts);
    }

    public static string Readback(Aircraft aircraft, Content content, double? unableSpeedKt, double? unableAltitudeFt = null)
    {
        var (lateral, altitudeFt, speedKt, approach, landing, ground, _, _, _, qnh, speedUntilNm, traffic) = content;
        string until = speedUntilNm is { } u ? $" until {u:0} miles" : "";
        var parts = new List<string>();
        string rwy = aircraft.DepartureRunway?.Id ?? "";
        switch (ground)
        {
            case GroundClearance.LineUpAndWait:
                parts.Add($"line up and wait runway {rwy}");
                break;
            case GroundClearance.Takeoff:
                parts.Add($"cleared for takeoff runway {rwy}");
                break;
            case GroundClearance.CancelTakeoff:
                parts.Add("holding position");
                break;
            case GroundClearance.LineUpBehind:
                parts.Add($"behind landing {traffic}, line up and wait runway {rwy} behind"); // 條件式許可一定要連條件一起複誦
                break;
        }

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
            case HoldClearance hold:
                parts.Add($"hold at {hold.Fix}, inbound {Hdg(hold.InboundDeg)}, right turns");
                break;
            case OwnNavigationClearance o:
                parts.Add($"own navigation direct {o.Fix}, descend via");
                break;
            case GoAroundClearance:
                parts.Add("going around");
                break;
        }

        if (altitudeFt is { } alt)
        {
            parts.Add($"maintain {Ft(alt)}" + (approach is not null ? " until established" : ""));
        }

        if (speedKt is { } spd && approach is null)
        {
            parts.Add($"speed {spd:0}{until}");
        }

        if (approach is not null)
        {
            parts.Add($"cleared ILS approach runway {approach}");
            if (speedKt is { } s)
            {
                parts.Add($"speed {s:0}{until}");
            }
        }

        if (landing is not null)
        {
            parts.Add(landing.Cleared ? $"cleared to land runway {landing.Runway}" : "continue approach");
        }

        if (qnh is not null)
        {
            parts.Add($"QNH {qnh}"); // QNH 一定要複誦
        }

        if (unableSpeedKt is { } unable)
        {
            parts.Add($"unable speed {unable:0}");
        }

        if (unableAltitudeFt is { } unableAlt)
        {
            parts.Add($"unable {Ft(unableAlt)}, established on the glideslope");
        }

        parts.Add(aircraft.SpokenCallsign);
        string text = string.Join(", ", parts);
        return char.ToUpperInvariant(text[0]) + text[1..];
    }

    /// <summary>
    /// 到場機進頻率報到：叫誰、我是誰、高度、程序。正在下降時報「passing 10900, descending 6000」
    /// （布拉格語料的「passing 2500 climbing 5000」那種說法），平飛報「maintaining 11000」。
    /// </summary>
    public static string CheckIn(Aircraft aircraft, string facility, char? atis = null)
    {
        double now = Math.Round(aircraft.AltitudeFt / 100) * 100;
        double cleared = aircraft.ClearedAltitudeFt;
        string altitude = aircraft.VerticalSpeedFpm < -300 && aircraft.AltitudeFt > cleared + 100
            ? $"passing {Ft(now)}, descending {Ft(cleared)}"
            : $"maintaining {Ft(now)}";
        string arrival = aircraft.Procedure is { } star ? $", {Star(star)} arrival" : "";
        string information = atis is { } letter ? $", information {Weather.LetterName(letter)}" : "";
        return $"{facility} Approach, {aircraft.SpokenCallsign}, {altitude}{arrival}{information}";
    }

    /// <summary>程序名照念法拆開：SENDA1A → SENDA 1 Alpha。</summary>
    private static string Star(string name)
    {
        int digit = name.IndexOfAny("0123456789".ToCharArray());
        if (digit <= 0 || digit != name.Length - 2 || !char.IsAsciiLetterUpper(name[^1]))
        {
            return name;
        }

        return $"{name[..digit]} {name[digit]} {Sim.Phonetic.Of(name[^1])}";
    }


    public static string SayAgain(Aircraft aircraft) => $"Say again, {aircraft.SpokenCallsign}";

    // 飛行員主動發話：呼號放最前面（複誦才放最後）。

    public static string ReadyForDeparture(Aircraft aircraft, string runway) =>
        $"{aircraft.SpokenCallsign}, holding point runway {runway}, ready for departure";

    public static string StillReadyForDeparture(Aircraft aircraft, string runway) =>
        $"{aircraft.SpokenCallsign}, still at the holding point runway {runway}, ready for departure";

    public static string RequestFurtherInstructions(Aircraft aircraft, string fix) =>
        $"{aircraft.SpokenCallsign}, approaching {fix}, request further instructions";

    public static string RequestLower(Aircraft aircraft) => $"{aircraft.SpokenCallsign}, request lower";

    /// <summary>算出來到 3 海浬會太高或太快：unable 是 ICAO 標準用語，要求引導重新進場。</summary>
    public static string UnableApproach(Aircraft aircraft, string why) =>
        $"{aircraft.SpokenCallsign}, unable to continue the approach, {why}, request vectors";

    public static string ThroughTheLocalizer(Aircraft aircraft, double headingDeg) =>
        $"{aircraft.SpokenCallsign}, through the localizer on heading {Hdg(headingDeg)}, request approach clearance";

    public static string EstablishedLocalizer(Aircraft aircraft, string runwayId) =>
        $"{aircraft.SpokenCallsign}, established localizer runway {runwayId}";

    /// <summary>
    /// 快到短五邊還沒有落地許可：報位置提醒塔台，不說「request landing clearance」（真實逐字稿裡沒有這種說法；
    /// 雪梨塔台的錄音是「seven miles final」「final runway 34L」）。
    /// </summary>
    public static string FinalReport(Aircraft aircraft, double finalNm, string runway) =>
        $"{aircraft.SpokenCallsign}, {finalNm.ToString("0", CultureInfo.InvariantCulture)} miles final runway {runway}";

    public static string HowLongToHold(Aircraft aircraft) => $"{aircraft.SpokenCallsign}, how much longer do you expect us to hold?";

    /// <summary>
    /// 遇險呼叫：MAYDAY 講三次，再報呼號、狀況、意圖（ICAO Annex 10）。
    /// 油量不足的照 ICAO 說「MAYDAY MAYDAY MAYDAY FUEL」，不另外講原因。
    /// </summary>
    public static string Mayday(Aircraft aircraft, EmergencyReason reason, string runway) => reason == EmergencyReason.Fuel
        ? $"MAYDAY MAYDAY MAYDAY FUEL, {aircraft.SpokenCallsign}, request priority landing runway {runway}"
        : $"MAYDAY MAYDAY MAYDAY, {aircraft.SpokenCallsign}, {EmergencyText(reason)}, request priority landing runway {runway}";

    /// <summary>ICAO 的 MINIMUM FUEL：告知再等下去就要宣告緊急，本身不要求優先。</summary>
    public static string MinimumFuel(Aircraft aircraft) => $"{aircraft.SpokenCallsign}, MINIMUM FUEL";

    private static string EmergencyText(EmergencyReason reason) => reason switch
    {
        EmergencyReason.SmokeInCabin => "smoke in the cabin",
        EmergencyReason.Medical => "medical emergency on board",
        _ => "suspected fuel leak",
    };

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

    /// <summary>
    /// 唸出來大約幾個字：數字一位一個字（「230」唸 two three zero），整千的高度唸「three thousand」兩個字。
    /// 用來算一句話佔頻率多久。
    /// </summary>
    public static int SpokenWords(string text)
    {
        int words = 0;
        foreach (var token in text.Split(new[] { ' ', ',' }, StringSplitOptions.RemoveEmptyEntries))
        {
            if (token.All(char.IsDigit))
            {
                string t = token.TrimEnd('0');
                words += token.Length >= 4 && token.Length - t.Length >= 3 ? token.Length - 3 + 1 : token.Length;
            }
            else
            {
                words++;
            }
        }

        return words;
    }

    private const string UntilEstablished = " until established on the localizer";

    private static string Ft(double ft) => ft.ToString("0", CultureInfo.InvariantCulture);
}

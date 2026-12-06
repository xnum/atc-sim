using System.Globalization;
using System.Text.RegularExpressions;
using AtcSim.Sim;

namespace AtcSim.Play;

/// <summary>
/// 把一行文字指令（「CAL101 H270 A030 S180 ILS」）變成遊戲裡同樣能下的指令。
/// 只收畫面上點得出來的：面板的航向、高度、速度格子和「許可 ILS」，右鍵選單上當下能按的項目（<see cref="SpecialCommands.IsAvailable"/>），
/// 進度條的拖排順序。不能做的事回一句原因，就像選單把項目灰掉；這一行整句不送。
/// </summary>
public static class Orders
{
    /// <summary>右鍵選單每一項的文字指令。新加的選單項目要在這裡有一個，不然測試會失敗。</summary>
    public static IReadOnlyDictionary<SpecialCommand, string> Verbs { get; } = new Dictionary<SpecialCommand, string>
    {
        [SpecialCommand.ClearedIlsApproach] = "ILS",
        [SpecialCommand.ProceedDirect] = "DCT",
        [SpecialCommand.Hold] = "HOLD",
        [SpecialCommand.ResumeOwnNavigation] = "RESUME",
        [SpecialCommand.ClearedToLand] = "LAND",
        [SpecialCommand.ContinueApproach] = "CONT",
        [SpecialCommand.GoAround] = "GA",
        [SpecialCommand.LineUpAndWait] = "LUW",
        [SpecialCommand.ClearedForTakeoff] = "TKOF",
        [SpecialCommand.CancelTakeoffClearance] = "CANCEL",
        [SpecialCommand.LineUpBehind] = "BEHIND",
        [SpecialCommand.Orbit] = "ORBIT",
        [SpecialCommand.Answer] = "ANS",
    };

    private static readonly Regex HeadingToken = new(@"^H(\d{1,3})([LR])?$", RegexOptions.Compiled);
    private static readonly Regex AltitudeToken = new(@"^A(\d{1,5})$", RegexOptions.Compiled);
    private static readonly Regex SpeedToken = new(@"^S(\d{3})(/4)?$", RegexOptions.Compiled);

    /// <summary>面板上「到 4nm」：速度守到五邊 4 海浬。</summary>
    private const double UntilNm = 4;

    public sealed record Parsed(IReadOnlyList<Command> Commands, string? Error)
    {
        public static Parsed Fail(string error) => new(Array.Empty<Command>(), error);
    }

    /// <summary>解析一行對一架飛機的指令，不改世界。Error 不是 null 就整行不送。</summary>
    public static Parsed Parse(World world, string line)
    {
        var tokens = line.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(t => t.ToUpperInvariant()).ToList();
        if (tokens.Count < 2)
        {
            return Parsed.Fail($"「{line}」：要寫呼號再加指令，例如 CAL101 A030 S180");
        }

        var a = world.Aircraft.FirstOrDefault(x => x.Callsign == tokens[0]);
        if (a is null || a.HandedOff)
        {
            return Parsed.Fail($"{tokens[0]} 不在你的頻率上（看 look 的清單）");
        }

        double? heading = null, altitude = null, speed = null, until = null;
        TurnDirection? turn = null;
        bool ils = false;
        var specials = new List<Command>();
        for (int i = 1; i < tokens.Count; i++)
        {
            string t = tokens[i];
            if (HeadingToken.Match(t) is { Success: true } h)
            {
                double deg = int.Parse(h.Groups[1].Value, CultureInfo.InvariantCulture);
                if (deg < 1 || deg > 360 || deg % ClearanceGrid.HeadingStepDeg != 0)
                {
                    return Parsed.Fail($"{t}：航向要是 005 到 360、5 度一格");
                }

                heading = deg;
                turn = h.Groups[2].Value switch { "L" => TurnDirection.Left, "R" => TurnDirection.Right, _ => null };
            }
            else if (AltitudeToken.Match(t) is { Success: true } alt)
            {
                double n = int.Parse(alt.Groups[1].Value, CultureInfo.InvariantCulture);
                double ft = n < 1000 ? n * 100 : n;
                if (ft < ClearanceGrid.MinAltitudeFt || ft > ClearanceGrid.MaxAltitudeFt || ft % ClearanceGrid.AltitudeStepFt != 0)
                {
                    return Parsed.Fail($"{t}：高度要是 A020 到 A160、1000 呎一格");
                }

                altitude = ft;
            }
            else if (SpeedToken.Match(t) is { Success: true } s)
            {
                double kt = int.Parse(s.Groups[1].Value, CultureInfo.InvariantCulture);
                if (kt < ClearanceGrid.MinSpeedKt || kt > ClearanceGrid.MaxSpeedKt || kt % ClearanceGrid.SpeedStepKt != 0)
                {
                    return Parsed.Fail($"{t}：速度要是 S120 到 S300、10 節一格");
                }

                if (!a.Type.AcceptsSpeed(kt))
                {
                    return Parsed.Fail($"{t}：{a.Type.Icao} 只能指定 {a.Type.MinSpeedKt:0} 到 {a.Type.MaxSpeedKt:0} 節");
                }

                speed = kt;
                if (s.Groups[2].Success)
                {
                    if (a.IsDeparture)
                    {
                        return Parsed.Fail($"{t}：「到 4nm」只給到場機");
                    }

                    until = UntilNm;
                }
            }
            else if (t == "ILS")
            {
                ils = true;
            }
            else
            {
                var (command, error, used) = Special(world, a, tokens, i);
                if (error is not null)
                {
                    return Parsed.Fail(error);
                }

                specials.Add(command!);
                i += used;
            }
        }

        var commands = new List<Command>();
        if (heading is not null || altitude is not null || speed is not null || ils)
        {
            // 面板只對空中、還在頻率上的飛機打得開（等待點上的離場機只在進度條上）。
            if (a.Phase != FlightPhase.Airborne)
            {
                return Parsed.Fail($"{a.Callsign} 不在空中，面板（航向、高度、速度、ILS）打不開；地上的離場機用 LUW、TKOF、BEHIND、CANCEL");
            }

            if (ils && !SpecialCommands.IsAvailable(world, a, SpecialCommand.ClearedIlsApproach))
            {
                return Parsed.Fail($"{a.Callsign} 已經許可過進場，ILS 不能再按");
            }

            if (heading is not null || altitude is not null || speed is not null)
            {
                commands.Add(new Transmit(a.Callsign, heading, turn, altitude, speed, until));
            }

            if (ils)
            {
                commands.Add(new ClearedApproach(a.Callsign, world.ActiveRunway!.Id));
            }
        }

        commands.AddRange(specials);
        return new Parsed(commands, null);
    }

    private static (Command? Command, string? Error, int Used) Special(World world, Aircraft a, List<string> tokens, int i)
    {
        string t = tokens[i];
        string? arg = i + 1 < tokens.Count ? tokens[i + 1] : null;
        var verb = Verbs.FirstOrDefault(v => v.Value == t);
        if (verb.Value is null)
        {
            return (null, $"看不懂「{t}」（help 有全部指令）", 0);
        }

        var special = verb.Key;
        if (special == SpecialCommand.Answer)
        {
            // 選單的「回應飛行員」，或面板什麼都不選直接送出（在空中、有話等你回時）。
            return SpecialCommands.IsAvailable(world, a, special) || (a.Phase == FlightPhase.Airborne && a.Pilot.AwaitingAnswer)
                ? (new AcknowledgeCheckIn(a.Callsign), null, 0)
                : (null, $"{a.Callsign} 沒有在等你回應", 0);
        }

        if (!SpecialCommands.IsAvailable(world, a, special))
        {
            string why = special == SpecialCommand.ClearedToLand && SpecialCommands.LandingBlocker(world, a) is { } blocker
                ? $"：{blocker}"
                : "";
            return (null, $"{a.Callsign} 現在不能 {t}{why}", 0);
        }

        string cs = a.Callsign;
        string runway = a.ApproachRunway?.Id ?? a.Pilot.Approach?.Commanded ?? world.ActiveRunway!.Id;
        switch (special)
        {
            case SpecialCommand.ProceedDirect or SpecialCommand.Hold:
                if (arg is null || !world.Airport!.Fixes.Any(f => f.Name == arg))
                {
                    return (null, $"{t} 後面要接航點名稱（map 有清單）", 0);
                }

                return (special == SpecialCommand.Hold ? new HoldAt(cs, arg) : new ProceedDirect(cs, arg), null, 1);
            case SpecialCommand.Orbit:
                return arg switch
                {
                    "L" => (new Orbit(cs, TurnDirection.Left), null, 1),
                    "R" => (new Orbit(cs, TurnDirection.Right), null, 1),
                    _ => (null, "ORBIT 後面要接 L 或 R", 0),
                };
            case SpecialCommand.LineUpBehind: // 能按就表示五邊上有那架
                return (new LineUpBehind(cs, SpecialCommands.LandingTraffic(world, a)!.Callsign), null, 0);
            default:
                Command command = special switch
                {
                    SpecialCommand.ClearedIlsApproach => new ClearedApproach(cs, world.ActiveRunway!.Id),
                    SpecialCommand.ResumeOwnNavigation => new ResumeOwnNavigation(cs),
                    SpecialCommand.ClearedToLand => new ClearedToLand(cs, runway),
                    SpecialCommand.ContinueApproach => new ContinueApproach(cs, runway),
                    SpecialCommand.GoAround => new GoAround(cs),
                    SpecialCommand.LineUpAndWait => new LineUpAndWait(cs),
                    SpecialCommand.ClearedForTakeoff => new ClearedForTakeoff(cs),
                    SpecialCommand.CancelTakeoffClearance => new CancelTakeoff(cs),
                    _ => throw new InvalidOperationException($"no command for {special}"),
                };
                return (command, null, 0);
        }
    }

    /// <summary>
    /// 到場進度條上拖排順序：寫在前面的照寫的順序，沒寫到的接在後面照現在的順序。「auto」恢復自動排序。
    /// 回傳錯誤訊息，成功為 null。
    /// </summary>
    public static string? Sequence(World world, IReadOnlyList<string> callsigns)
    {
        if (callsigns is ["AUTO"])
        {
            world.SetArrivalSequence(null);
            return null;
        }

        var arrivals = world.ArrivalOrder().Select(a => a.Callsign).ToList();
        if (callsigns.FirstOrDefault(c => !arrivals.Contains(c)) is { } unknown)
        {
            return $"{unknown} 不在到場進度條上";
        }

        world.SetArrivalSequence(callsigns.Concat(arrivals.Where(c => !callsigns.Contains(c))).ToList());
        return null;
    }
}

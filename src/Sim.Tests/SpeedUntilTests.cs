using AtcSim.Sim.Data;

namespace AtcSim.Sim.Tests;

/// <summary>
/// 「reduce speed to 160 knots until 4 miles final」（布拉格、伯恩的錄音都這樣講，見 docs/transcript-research.md）：
/// 管制員講明速度守到哪裡，飛行員到那裡才自己減到進場速度。沒講就是平常的 5 海浬。
/// 晚 1 海浬減速，前後兩架在五邊上被壓縮的距離就少一點，這是玩家排緊間隔的工具。
/// </summary>
public class SpeedUntilTests
{
    private static readonly DataCatalog Catalog = DataCatalog.LoadEmbedded();
    private static readonly AirportData Airport = Catalog.Airports["ZKES"];
    private static readonly Runway Rwy = Airport.Runways[0];
    private static readonly PilotModel Pilot = Catalog.Pilot.WithMistakes(0);

    private static (World World, Aircraft Aircraft) OnFinal(string type, double kt, double? untilNm)
    {
        var world = new World(Airport, Pilot, seed: 1);
        var a = new Aircraft("KTR1", Catalog.AircraftTypes[type], Rwy.Threshold.Move(Rwy.CourseDeg + 180, 12), Rwy.CourseDeg,
            Math.Min(3000, Ils.GlidepathFt(Rwy, 12) - 150), kt);
        world.Add(a);
        world.Issue(new Transmit("KTR1", SpeedKt: kt, SpeedUntilNm: untilNm));
        world.Issue(new ClearedApproach("KTR1", Rwy.Id));
        world.Issue(new ClearedToLand("KTR1", Rwy.Id));
        return (world, a);
    }

    /// <summary>資料檔裡的每一種機型：之後加的機型自動算進來。</summary>
    public static TheoryData<string> AllTypes() => new(Catalog.AircraftTypes.Keys);

    /// <summary>飛到離跑道頭 <paramref name="nm"/> 海浬時的指示空速。</summary>
    private static double IasAt(World world, Aircraft a, double nm)
    {
        while (world.TimeSeconds < 600 && Ils.AlongTrackNm(Rwy, a.Position) > nm)
        {
            world.Advance(World.TickSeconds);
        }

        return a.IasKt;
    }

    [Theory]
    [MemberData(nameof(AllTypes))]
    public void Every_type_holds_160_knots_to_4_miles_and_still_lands_stable(string type)
    {
        var (world, a) = OnFinal(type, 160, untilNm: 4);
        Assert.Equal(160, IasAt(world, a, 4.1), 1);

        world.Advance(300);
        Assert.Contains(world.Events, e => e is { Kind: SimEventKind.Landed, Callsign: "KTR1" });
        Assert.DoesNotContain(world.Events, e => e.Kind == SimEventKind.GoAround);
        Assert.Contains(world.Radio, m => m is { Speaker: Speaker.Controller } && m.Text.Contains("160 knots until 4 miles final"));
        Assert.Contains(world.Radio, m => m is { Speaker: Speaker.Pilot } && m.Text.Contains("speed 160 knots until 4 miles"));
    }

    [Fact]
    public void Without_the_until_the_pilot_slows_down_from_5_miles_as_before()
    {
        var (world, a) = OnFinal("B738", 180, untilNm: null);
        Assert.True(IasAt(world, a, 4.1) < 170, "already slowing between 5 and 4 miles");
        Assert.DoesNotContain(world.Radio, m => m.Text.Contains("until 4"));
    }

    [Fact]
    public void A_later_plain_speed_cancels_the_until_and_a_go_around_does_too()
    {
        var (world, a) = OnFinal("B738", 180, untilNm: 4);
        world.Advance(30);
        Assert.Equal(4, a.SpeedUntilNm);

        world.Issue(new Transmit("KTR1", SpeedKt: 170));
        world.Advance(15);
        Assert.Equal(170, a.AssignedSpeedKt);
        Assert.Null(a.SpeedUntilNm); // 新的速度指令沒講 until：回到平常的 5 海浬

        world.Issue(new Transmit("KTR1", SpeedKt: 180, SpeedUntilNm: 4));
        world.Advance(15);
        Assert.Equal(4, a.SpeedUntilNm);
        world.Issue(new GoAround("KTR1"));
        world.Advance(15);
        Assert.Null(a.SpeedUntilNm); // 重飛速度不帶「到 4 海浬」，下一次進場不會晚減速
    }

    [Fact]
    public void Resuming_the_procedure_drops_the_until_together_with_the_speed()
    {
        // 「到 4 海浬」跟著那個速度走：速度取消了，下一次進場沒給速度時照平常 5 海浬減速。
        var a = TestAircraft.At(altitudeFt: 11000, iasKt: 250, headingDeg: 0,
            route: new[] { new RoutePoint("A", new Vec2(0, 0), 11000, 250), new RoutePoint("B", new Vec2(0, 20), 8000, null) });
        var world = new World(Airport, Pilot, seed: 1);
        world.Add(a);
        world.Issue(new Transmit(a.Callsign, SpeedKt: 220, SpeedUntilNm: 4));
        world.Advance(15);
        Assert.Equal(4, a.SpeedUntilNm);

        world.Issue(new ResumeOwnNavigation(a.Callsign));
        world.Advance(15);
        Assert.Null(a.AssignedSpeedKt);
        Assert.Null(a.SpeedUntilNm);
    }

    [Theory]
    [MemberData(nameof(AllTypes))]
    public void Too_fast_until_4_miles_is_warned_about_while_the_controller_can_still_fix_it(string type)
    {
        // 速度給太快、守到 4 海浬會來不及減：飛行員要在 5 海浬之前開口（unable to continue the approach），
        // 玩家還有至少 1 海浬能改速度或重新引導；不能到 3 海浬才突然重飛。面板上能選的速度（每 10 節）逐一試。
        var aircraftType = Catalog.AircraftTypes[type];
        int goArounds = 0;
        for (double kt = 160; kt <= 250; kt += 10)
        {
            if (!aircraftType.AcceptsSpeed(kt))
            {
                continue;
            }

            var (world, a) = OnFinal(type, kt, untilNm: 4);
            double? warnedAtNm = null;
            while (world.TimeSeconds < 400 && world.Aircraft.Contains(a) && !world.Events.Any(e => e.Kind == SimEventKind.GoAround))
            {
                world.Advance(World.TickSeconds);
                if (warnedAtNm is null && world.Radio.Any(m => m.Speaker == Speaker.Pilot && m.Text.Contains("unable to continue the approach")))
                {
                    warnedAtNm = Ils.AlongTrackNm(Rwy, a.Position);
                }
            }

            if (world.Events.Any(e => e.Kind == SimEventKind.GoAround))
            {
                goArounds++;
                Assert.True(warnedAtNm > 5, $"{type} {kt} kt until 4 miles: warned at {warnedAtNm?.ToString("F1") ?? "never"} nm");
            }
        }

        Assert.True(goArounds > 0, "some panel speed is too fast to hold to 4 miles");
    }
}

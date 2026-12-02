using AtcSim.Sim.Data;
using static AtcSim.Sim.Tests.TestAircraft;

namespace AtcSim.Sim.Tests;

public class PilotTests
{
    // 固定延遲：3 秒後複誦，再 2 秒後執行。
    private static PilotModel Delays(double errorChance = 0, double sayAgainChance = 0, double noResponseChance = 0) =>
        new(3, 3, 2, 2, errorChance, sayAgainChance, NoResponseChance: noResponseChance);

    private static (World World, Aircraft Aircraft) Setup(PilotModel model, int seed = 0, double altitudeFt = 8000, double iasKt = 220)
    {
        var aircraft = At(altitudeFt, iasKt, headingDeg: 0);
        var world = new World(pilot: model, seed: seed);
        world.Add(aircraft);
        return (world, aircraft);
    }

    [Fact]
    public void Pilot_reads_back_after_a_delay_and_acts_after_another()
    {
        // 管制員必須預期延遲：下指令到飛機開始轉，中間有好幾秒。
        var (world, aircraft) = Setup(Delays());
        world.Issue(new Transmit(aircraft.Callsign, HeadingDeg: 90, AltitudeFt: 5000));

        world.Advance(2.75);
        Assert.Equal(ClearancePhase.Sent, aircraft.Pilot.Lateral!.Phase);
        Assert.Equal(ClearancePhase.Sent, aircraft.Pilot.Altitude!.Phase);
        Assert.Single(world.Radio);

        world.Advance(0.5);
        Assert.Equal(ClearancePhase.ReadBack, aircraft.Pilot.Lateral!.Phase);
        Assert.Equal(2, world.Radio.Count);
        Assert.Equal(Speaker.Pilot, world.Radio[1].Speaker);
        Assert.Equal(0, aircraft.HeadingDeg, 1e-9); // 複誦了，但還沒動作

        world.Advance(2);
        Assert.Equal(ClearancePhase.Executing, aircraft.Pilot.Lateral!.Phase);
        Assert.True(aircraft.HeadingDeg > 0);
        Assert.True(aircraft.VerticalSpeedFpm < 0);
    }

    [Fact]
    public void Wrong_readback_is_flown_as_read_back()
    {
        // 複誦錯誤不會被系統攔下：管制員沒抓到，飛機就照錯的值飛。
        var (world, aircraft) = Setup(Delays(errorChance: 1));
        world.Issue(new Transmit(aircraft.Callsign, AltitudeFt: 5000));

        world.Advance(6);
        var clearance = aircraft.Pilot.Altitude!;
        Assert.Equal(5000, clearance.Commanded);
        Assert.NotEqual(5000, clearance.ReadBack);

        world.Advance(300);
        Assert.Equal(clearance.ReadBack, aircraft.AltitudeFt, 1e-6);
    }

    [Fact]
    public void Wrong_readback_lands_on_a_panel_slot_that_differs_from_both_command_and_current_state()
    {
        // 在 5000 呎叫它下到 4000：錯一格可能是 3000 或 5000，但 5000 等於維持現狀，
        // 玩家看到「沒動」不會覺得是錯誤，所以只能錯成 3000。
        for (int seed = 0; seed < 20; seed++)
        {
            var (world, aircraft) = Setup(Delays(errorChance: 1), seed, altitudeFt: 5000);
            world.Issue(new Transmit(aircraft.Callsign, AltitudeFt: 4000));
            world.Advance(4);

            Assert.Equal(3000, aircraft.Pilot.Altitude!.ReadBack);
        }
    }

    [Fact]
    public void A_new_instruction_replaces_the_pending_one_for_the_same_field_only()
    {
        // 這是糾正錯誤的方式：同一欄位重講就以新的為準；同一句裡沒重講的欄位不受影響。
        var (world, aircraft) = Setup(Delays());
        world.Issue(new Transmit(aircraft.Callsign, HeadingDeg: 90, AltitudeFt: 5000));
        world.Advance(1);
        world.Issue(new Transmit(aircraft.Callsign, AltitudeFt: 7000));

        world.Advance(300);

        Assert.Equal(7000, aircraft.AltitudeFt, 1e-6);
        Assert.Equal(90, aircraft.HeadingDeg, 1e-6);
        Assert.Equal(7000, aircraft.Pilot.Altitude!.ReadBack);
        // 飛行員不會把已被取代的值念出來，否則管制員會以為它又改回去了。
        Assert.DoesNotContain(world.Radio, m => m.Speaker == Speaker.Pilot && m.Text.Contains("5000"));
    }

    [Fact]
    public void Correcting_after_execution_also_replaces_the_instruction()
    {
        var (world, aircraft) = Setup(Delays());
        world.Issue(new Transmit(aircraft.Callsign, HeadingDeg: 90));
        world.Advance(10);
        world.Issue(new Transmit(aircraft.Callsign, HeadingDeg: 60));

        world.Advance(120);

        Assert.Equal(60, aircraft.HeadingDeg, 1e-6);
        Assert.Equal(90, ((HeadingClearance)aircraft.Pilot.Lateral!.Previous!.ReadBack).HeadingDeg);
    }

    public static TheoryData<string> Types => new(DataCatalog.LoadEmbedded().AircraftTypes.Keys);

    [Theory]
    [MemberData(nameof(Types))]
    public void The_speeds_the_panel_greys_out_are_exactly_the_ones_the_pilot_refuses(string icao)
    {
        // 面板把機型飛不了的速度灰掉，玩家不用背每個機型的範圍。灰掉的格子要和飛行員回 Unable 完全一致：
        // 灰掉了卻其實能飛，玩家少了工具；沒灰掉卻被拒絕，灰掉就沒意義。12000 呎，不受 250 節限制。
        var type = DataCatalog.LoadEmbedded().AircraftTypes[icao];
        int greyed = 0;
        for (double kt = ClearanceGrid.MinSpeedKt; kt <= ClearanceGrid.MaxSpeedKt; kt += ClearanceGrid.SpeedStepKt)
        {
            var aircraft = new Aircraft("KTR1", type, new Vec2(0, 0), 0, 12000, Math.Clamp(220, type.MinSpeedKt, type.MaxSpeedKt));
            var world = new World(pilot: Delays());
            world.Add(aircraft);
            world.Issue(new Transmit("KTR1", SpeedKt: kt));
            world.Advance(10);

            Assert.Equal(!type.AcceptsSpeed(kt), aircraft.Pilot.Speed!.Phase == ClearancePhase.Unable);
            greyed += type.AcceptsSpeed(kt) ? 0 : 1;
        }

        Assert.True(greyed > 0, $"{icao}: the panel grid has speeds this type cannot fly, so some cells must be grey");
    }

    [Fact]
    public void Pilot_refuses_a_speed_outside_the_aircraft_envelope_but_does_the_rest()
    {
        // Unable 有原因：低於 10000 呎超過 250 節。同一句的航向照做。
        var (world, aircraft) = Setup(Delays());
        world.Issue(new Transmit(aircraft.Callsign, HeadingDeg: 90, SpeedKt: 280));

        world.Advance(60);

        Assert.Equal(ClearancePhase.Unable, aircraft.Pilot.Speed!.Phase);
        Assert.Equal(220, aircraft.IasKt, 1e-6);
        Assert.Equal(90, aircraft.HeadingDeg, 1e-6);
        Assert.Contains("unable speed 280", world.Radio[^1].Text);
    }

    [Fact]
    public void Say_again_drops_the_whole_transmission()
    {
        var (world, aircraft) = Setup(Delays(sayAgainChance: 1));
        world.Issue(new Transmit(aircraft.Callsign, HeadingDeg: 90, AltitudeFt: 5000));

        world.Advance(60);

        Assert.Equal(ClearancePhase.SayAgain, aircraft.Pilot.Lateral!.Phase);
        Assert.Equal(ClearancePhase.SayAgain, aircraft.Pilot.Altitude!.Phase);
        Assert.Equal(0, aircraft.HeadingDeg, 1e-9);
        Assert.Equal(8000, aircraft.AltitudeFt, 1e-9);
    }

    [Fact]
    public void Long_transmissions_are_read_back_wrong_more_often_than_short_ones()
    {
        // 講越長越容易錯：把三件事併成一句省了頻率，代價是比較常要糾正。機率是每一項一份。
        static double WrongRate(Func<string, Transmit> transmit)
        {
            int wrong = 0;
            const int runs = 400;
            for (int seed = 0; seed < runs; seed++)
            {
                var (world, aircraft) = Setup(Delays(errorChance: 0.1), seed);
                world.Issue(transmit(aircraft.Callsign));
                world.Advance(4);
                var p = aircraft.Pilot;
                bool isWrong = p.Lateral is { } l && l.ReadBack != l.Commanded
                    || p.Altitude is { } a && a.ReadBack != a.Commanded
                    || p.Speed is { } s && s.ReadBack != s.Commanded;
                wrong += isWrong ? 1 : 0;
            }

            return (double)wrong / runs;
        }

        double one = WrongRate(c => new Transmit(c, AltitudeFt: 5000));
        double three = WrongRate(c => new Transmit(c, HeadingDeg: 90, AltitudeFt: 5000, SpeedKt: 200));

        Assert.InRange(one, 0.05, 0.15);
        Assert.InRange(three, 0.22, 0.38);
    }

    [Fact]
    public void An_aircraft_that_did_not_hear_neither_answers_nor_acts_and_keeps_showing_the_call_as_unanswered()
    {
        // 沒聽到不會有任何聲音或提示：管制員要從「一直等不到複誦」自己發現。
        var (world, aircraft) = Setup(Delays(noResponseChance: 1));
        world.Issue(new Transmit(aircraft.Callsign, HeadingDeg: 90, AltitudeFt: 5000));

        world.Advance(120);

        Assert.Equal(ClearancePhase.NoResponse, aircraft.Pilot.Lateral!.Phase);
        Assert.Equal(ClearancePhase.NoResponse, aircraft.Pilot.Altitude!.Phase);
        Assert.Equal(new HeadingClearance(90, null), aircraft.Pilot.Lateral.Commanded);
        Assert.Equal(0, aircraft.HeadingDeg, 1e-9);
        Assert.Equal(8000, aircraft.AltitudeFt, 1e-9);
        Assert.Equal(Speaker.Controller, Assert.Single(world.Radio).Speaker);
        Assert.Null(world.AwaitingReadback);
    }

    [Fact]
    public void Saying_it_again_after_no_response_gets_it_done()
    {
        // 補救的方式和糾正錯誤一樣：同一欄位重講。找一個第一次沒聽到、第二次聽到的種子。
        for (int seed = 0; seed < 50; seed++)
        {
            var (world, aircraft) = Setup(Delays(noResponseChance: 0.5), seed);
            world.Issue(new Transmit(aircraft.Callsign, HeadingDeg: 90));
            world.Advance(20);
            if (aircraft.Pilot.Lateral!.Phase != ClearancePhase.NoResponse)
            {
                continue;
            }

            world.Issue(new Transmit(aircraft.Callsign, HeadingDeg: 90));
            world.Advance(60);
            if (aircraft.Pilot.Lateral!.Phase == ClearancePhase.NoResponse)
            {
                continue;
            }

            Assert.Equal(ClearancePhase.Executing, aircraft.Pilot.Lateral.Phase);
            Assert.Equal(90, aircraft.HeadingDeg, 1e-6);
            return;
        }

        Assert.Fail("no seed where the first call went unheard and the second was heard");
    }

    [Fact]
    public void Forced_turn_direction_survives_the_trip_through_the_pilot()
    {
        // 面板送出的反向大轉要原樣傳到自動駕駛，不能在飛行員這一層變回最短方向。
        var (world, aircraft) = Setup(PilotModel.Instant, iasKt: 160, altitudeFt: 0);
        world.Issue(new Transmit(aircraft.Callsign, HeadingDeg: 90, Turn: TurnDirection.Left));

        world.Advance(30);

        Assert.Equal(270, aircraft.HeadingDeg, 1e-6);
        Assert.StartsWith("Left heading 090", world.Radio[^1].Text);
    }

    [Fact]
    public void Same_seed_and_commands_give_the_same_radio_and_flight()
    {
        static (IReadOnlyList<RadioMessage>, Vec2) Run(int seed)
        {
            var (world, aircraft) = Setup(new PilotModel(1, 5, 1, 3, 0.5, 0.2), seed);
            for (int i = 0; i < 10; i++)
            {
                world.Issue(new Transmit(aircraft.Callsign, HeadingDeg: 30 * i, AltitudeFt: 3000 + 1000 * i, SpeedKt: 200 + 10 * (i % 3)));
                world.Advance(15);
            }

            return (world.Radio, aircraft.Position);
        }

        var (radioA, posA) = Run(seed: 7);
        var (radioB, posB) = Run(seed: 7);

        Assert.Equal(radioA, radioB);
        Assert.Equal(posA, posB);
    }
}

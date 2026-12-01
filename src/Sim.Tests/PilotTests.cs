using AtcSim.Sim.Data;
using static AtcSim.Sim.Tests.TestAircraft;

namespace AtcSim.Sim.Tests;

public class PilotTests
{
    // 固定延遲：3 秒後複誦，再 2 秒後執行。
    private static PilotModel Delays(double errorChance = 0, double sayAgainChance = 0) =>
        new(3, 3, 2, 2, errorChance, sayAgainChance);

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

using static AtcSim.Sim.Tests.TestAircraft;

namespace AtcSim.Sim.Tests;

public class AircraftMotionTests
{
    private const double Tolerance = 1e-9;

    [Fact]
    public void Turning_90_degrees_takes_30_seconds_at_approach_speed()
    {
        // 慢速時坡度夠用，飛機以標準轉率轉彎：不會瞬間轉向，管制員必須提前下指令。
        var aircraft = At(altitudeFt: 0, iasKt: 160, headingDeg: 0);
        var world = WorldWith(aircraft);
        world.Issue(new AssignHeading(aircraft.Callsign, 90));

        world.Advance(15);
        Assert.Equal(45, aircraft.HeadingDeg, Tolerance);

        world.Advance(15);
        Assert.Equal(90, aircraft.HeadingDeg, Tolerance);
    }

    [Fact]
    public void Fast_aircraft_turn_slower_than_standard_rate_because_bank_is_limited()
    {
        // 300 節真空速要標準轉率需要約 40° 坡度，客機只壓 25°，所以高速時轉彎半徑大很多。
        var aircraft = At(altitudeFt: 10000, iasKt: 250, headingDeg: 0);
        var world = WorldWith(aircraft);
        world.Issue(new AssignHeading(aircraft.Callsign, 90));

        world.Advance(30);

        Assert.InRange(aircraft.HeadingDeg, 40, 60);
    }

    [Fact]
    public void Turns_the_short_way_across_north()
    {
        var aircraft = At(altitudeFt: 0, iasKt: 160, headingDeg: 350);
        var world = WorldWith(aircraft);
        world.Issue(new AssignHeading(aircraft.Callsign, 10));

        world.Advance(2);

        Assert.Equal(356, aircraft.HeadingDeg, Tolerance); // 右轉 6°，不是左轉
    }

    [Fact]
    public void Forced_turn_direction_takes_the_long_way_round()
    {
        // 「左轉航向 090」從 000 出發要左轉 270°：用來讓飛機繞一圈拉開間隔。
        var aircraft = At(altitudeFt: 0, iasKt: 160, headingDeg: 0);
        var world = WorldWith(aircraft);
        world.Issue(new AssignHeading(aircraft.Callsign, 90, TurnDirection.Left));

        world.Advance(30);
        Assert.Equal(270, aircraft.HeadingDeg, 1e-6);

        world.Advance(59);
        Assert.InRange(aircraft.HeadingDeg, 90.1, 100); // 左轉，從 093 這一側接近 090

        world.Advance(1);
        Assert.Equal(90, aircraft.HeadingDeg, 1e-6);
    }

    [Fact]
    public void Flies_along_its_heading_at_ground_speed()
    {
        var aircraft = At(altitudeFt: 0, iasKt: 240, headingDeg: 90);
        var world = WorldWith(aircraft);

        world.Advance(60);

        Assert.Equal(4, aircraft.Position.X, Tolerance); // 海平面無風，240 節飛一分鐘 = 4 海浬
        Assert.Equal(0, aircraft.Position.Y, Tolerance);
    }

    [Fact]
    public void Same_indicated_speed_covers_more_ground_at_altitude()
    {
        // 到場飛機一路下降，地速會變慢，前後機的間隔因此被壓縮。管制員要能預期這件事。
        var low = At(altitudeFt: 0, iasKt: 250);
        var high = At(altitudeFt: 9000, iasKt: 250);
        var world = new World();
        world.Add(low);
        world.Add(high);

        world.Advance(60);

        Assert.True(high.Position.Y > low.Position.Y * 1.15,
            $"high {high.Position.Y:F2}nm vs low {low.Position.Y:F2}nm");
    }

    [Fact]
    public void Result_does_not_depend_on_how_frames_slice_time()
    {
        // 重播與不同幀率都依賴這點：同樣的指令序列必須得到同樣的狀態。
        var a = At(altitudeFt: 0, iasKt: 240);
        var b = At(altitudeFt: 0, iasKt: 240);
        var oneChunk = WorldWith(a);
        var manyFrames = WorldWith(b);
        oneChunk.Issue(new AssignHeading(a.Callsign, 120));
        manyFrames.Issue(new AssignHeading(b.Callsign, 120));

        // 60 fps 是 Godot 預設幀率；1/60 累加 600 次會略小於 10，最容易少算一步。
        oneChunk.Advance(10);
        for (int i = 0; i < 600; i++)
        {
            manyFrames.Advance(1.0 / 60);
        }

        Assert.Equal(oneChunk.Tick, manyFrames.Tick);
        Assert.Equal(a.HeadingDeg, b.HeadingDeg);
        Assert.Equal(a.Position, b.Position);
    }
}

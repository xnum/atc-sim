using AtcSim.Sim;

namespace AtcSim.Sim.Tests;

public class AircraftMotionTests
{
    private const double Tolerance = 1e-9;

    private static World WorldWith(Aircraft aircraft)
    {
        var world = new World();
        world.Add(aircraft);
        return world;
    }

    [Fact]
    public void Turning_90_degrees_takes_30_seconds_because_aircraft_turn_at_standard_rate()
    {
        var aircraft = new Aircraft("EVA123", 0, 0, headingDeg: 0, groundSpeedKt: 240);
        var world = WorldWith(aircraft);
        world.Issue(new AssignHeading("EVA123", 90));

        world.Advance(15);
        Assert.Equal(45, aircraft.HeadingDeg, Tolerance); // 半途，不是瞬間轉到

        world.Advance(15);
        Assert.Equal(90, aircraft.HeadingDeg, Tolerance);
    }

    [Fact]
    public void Turns_the_short_way_across_north()
    {
        var aircraft = new Aircraft("EVA123", 0, 0, headingDeg: 350, groundSpeedKt: 240);
        var world = WorldWith(aircraft);
        world.Issue(new AssignHeading("EVA123", 10));

        world.Advance(2);

        Assert.Equal(356, aircraft.HeadingDeg, Tolerance); // 右轉 6°，不是左轉
    }

    [Fact]
    public void Flies_along_its_heading_at_ground_speed()
    {
        var aircraft = new Aircraft("EVA123", 0, 0, headingDeg: 90, groundSpeedKt: 240);
        var world = WorldWith(aircraft);

        world.Advance(60);

        Assert.Equal(4, aircraft.X, Tolerance); // 240kt 飛一分鐘 = 4nm
        Assert.Equal(0, aircraft.Y, Tolerance);
    }

    [Fact]
    public void Result_does_not_depend_on_how_frames_slice_time()
    {
        // 重播與不同幀率都依賴這點：同樣的指令序列必須得到同樣的狀態。
        var a = new Aircraft("EVA123", 0, 0, headingDeg: 0, groundSpeedKt: 240);
        var b = new Aircraft("EVA123", 0, 0, headingDeg: 0, groundSpeedKt: 240);
        var oneChunk = WorldWith(a);
        var manyFrames = WorldWith(b);
        oneChunk.Issue(new AssignHeading("EVA123", 120));
        manyFrames.Issue(new AssignHeading("EVA123", 120));

        // 60 fps 是 Godot 預設幀率；1/60 累加 600 次會略小於 10，最容易少算一步。
        oneChunk.Advance(10);
        for (int i = 0; i < 600; i++)
        {
            manyFrames.Advance(1.0 / 60);
        }

        Assert.Equal(oneChunk.Tick, manyFrames.Tick);
        Assert.Equal(a.HeadingDeg, b.HeadingDeg);
        Assert.Equal(a.X, b.X);
        Assert.Equal(a.Y, b.Y);
    }
}

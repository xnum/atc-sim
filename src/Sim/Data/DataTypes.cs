namespace AtcSim.Sim.Data;

public enum WakeCategory { Light, Medium, Heavy }

/// <summary>機型性能。數值是近似值，用來呈現機型差異，不是真實性能手冊。</summary>
public sealed record AircraftType(
    string Icao,
    WakeCategory Wake,
    double ClimbFpm,
    double DescentFpm,
    double AccelKtPerSec,
    double DecelKtPerSec);

public sealed record Runway(string Id, Vec2 Threshold, double CourseDeg, double LengthNm, double ElevationFt);

public sealed record Fix(string Name, Vec2 Pos);

/// <summary>到場程序上的一個點。高度是「在此高度通過」，速度是「通過時的速度」。</summary>
public sealed record StarFix(string Fix, double? AltFt = null, double? SpeedKt = null);

public sealed record Star(string Name, IReadOnlyList<StarFix> Fixes);

public sealed record AirportData(
    string Icao,
    string Name,
    IReadOnlyList<Runway> Runways,
    IReadOnlyList<Fix> Fixes,
    IReadOnlyList<Star> Stars,
    IReadOnlyList<Vec2> Coastline);

public sealed record Spawn(double AtSec, string Callsign, string Type, string Star);

public sealed record Scenario(string Name, string Airport, IReadOnlyList<Spawn> Spawns);

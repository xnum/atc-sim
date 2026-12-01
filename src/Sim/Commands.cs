namespace AtcSim.Sim;

/// <summary>玩家（或重播、測試、之後的語音輸入）對模擬下的指令。核心只透過指令改變狀態。</summary>
public abstract record Command(string Callsign);

public sealed record AssignHeading(string Callsign, double HeadingDeg) : Command(Callsign);

public sealed record AssignAltitude(string Callsign, double AltitudeFt) : Command(Callsign);

public sealed record AssignSpeed(string Callsign, double SpeedKt) : Command(Callsign);

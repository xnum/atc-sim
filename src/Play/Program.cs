using System.Globalization;
using System.Text;
using AtcSim.Play;
using AtcSim.Sim;
using AtcSim.Sim.Data;

// 文字試玩：不開 Godot，用文字指令玩一局正式遊戲（docs/design.md「文字試玩」）。
// 每次執行從存檔接著玩，最後印出局面並存回去；印出來的東西也附加到 <存檔>.log。
Console.OutputEncoding = Encoding.UTF8;
CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;

var argv = args.ToList();
string? path = null;
if (argv.IndexOf("--session") is var at and >= 0 && at + 1 < argv.Count)
{
    path = argv[at + 1];
    argv.RemoveRange(at, 2);
}

var instructions = argv.SelectMany(a => a.Split(';')).Select(a => a.Trim()).Where(a => a.Length > 0).ToList();
if (instructions.Count == 0 || instructions[0].Equals("help", StringComparison.OrdinalIgnoreCase))
{
    using var manual = typeof(Orders).Assembly.GetManifestResourceStream("manual.md")!;
    Console.Write(new StreamReader(manual).ReadToEnd());
    return 0;
}

if (path is null)
{
    Console.Error.WriteLine("要給 --session <存檔路徑>");
    return 2;
}

var catalog = DataCatalog.LoadEmbedded();
var output = new StringBuilder();
Session session;
bool report = false;
var first = instructions[0].Split(' ', StringSplitOptions.RemoveEmptyEntries);
if (first[0].Equals("new", StringComparison.OrdinalIgnoreCase))
{
    if (first.Length != 3 || !Enum.TryParse<TrafficLevel>(first[1], true, out var level) || !int.TryParse(first[2], out int seed))
    {
        Console.Error.WriteLine("用法：new light|medium|heavy <種子>");
        return 2;
    }

    session = Session.New(catalog, level, seed);
    output.AppendLine($"開新的一局：交通量 {level}，種子 {seed}。空域圖用 map 看，指令說明用 help 看。");
    instructions.RemoveAt(0);
    report = true;
}
else
{
    try
    {
        session = Session.Open(catalog, path);
    }
    catch (Exception e) when (e is FileNotFoundException or InvalidDataException)
    {
        Console.Error.WriteLine(e.Message);
        return 1;
    }
}

var w = session.World;
for (int index = 0; index < instructions.Count; index++)
{
    string line = instructions[index];
    var words = line.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(x => x.ToUpperInvariant()).ToList();
    string? error = null;
    switch (words[0])
    {
        case "WAIT":
            double seconds = words.Count > 1 && double.TryParse(words[1], CultureInfo.InvariantCulture, out double s) ? s : 30;
            double start = w.TimeSeconds;
            string? stop = session.Wait(seconds);
            output.AppendLine(stop is null
                ? $"> wait {Math.Min(seconds, Session.MaxWaitSec):0}：走了 {w.TimeSeconds - start:0} 秒"
                : $"> wait {Math.Min(seconds, Session.MaxWaitSec):0}：走了 {w.TimeSeconds - start:0} 秒就停下，{stop}");
            report = true;
            break;
        case "LOOK":
            report = true;
            break;
        case "MAP":
            output.Append(Report.Map(w, catalog));
            break;
        case "MEASURE" when words.Count == 3:
            output.AppendLine("> " + Report.Measure(w, words[1], words[2]));
            break;
        case "SEQ" when words.Count > 1:
            error = Orders.Sequence(w, words.Skip(1).ToList());
            if (error is null)
            {
                output.AppendLine($"> {line}：到場順序改好了");
                report = true;
            }

            break;
        default:
            var parsed = Orders.Parse(w, line);
            error = parsed.Error;
            if (error is null)
            {
                foreach (var command in parsed.Commands)
                {
                    w.Issue(command);
                }

                output.AppendLine($"> {line}：送出");
                report = true;
            }

            break;
    }

    if (error is not null)
    {
        output.AppendLine($"> {line}：不行，{error}");
        int rest = instructions.Count - index - 1;
        if (rest > 0)
        {
            output.AppendLine($"  （後面 {rest} 個沒有執行）");
        }

        report = true;
        break;
    }
}

if (report)
{
    output.Append(Report.Now(session));
}

session.SaveTo(path);
Console.Write(output);
File.AppendAllText(path + ".log", $"$ {string.Join(" | ", args.Where(a => a != "--session" && a != path))}\n{output}\n");
return 0;

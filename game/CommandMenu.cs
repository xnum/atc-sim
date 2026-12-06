using System;
using System.Collections.Generic;
using System.Linq;
using AtcSim.Sim;
using Godot;

namespace AtcSim.Game;

/// <summary>
/// 右鍵點飛機的特殊指令選單。項目與順序固定，當下說不出口的項目停用而不隱藏，
/// 讓每個指令永遠在同一個位置。
/// </summary>
public partial class CommandMenu : PopupMenu
{
    private static readonly Dictionary<SpecialCommand, string> Labels = new()
    {
        [SpecialCommand.ClearedIlsApproach] = "許可 ILS 進場",
        [SpecialCommand.ProceedDirect] = "直飛航點",
        [SpecialCommand.Hold] = "在航點等待",
        [SpecialCommand.ResumeOwnNavigation] = "恢復照程序飛",
        [SpecialCommand.ClearedToLand] = "許可落地",
        [SpecialCommand.ContinueApproach] = "繼續進場（落地許可晚點給）",
        [SpecialCommand.GoAround] = "重飛",
        [SpecialCommand.LineUpAndWait] = "進跑道等待",
        [SpecialCommand.ClearedForTakeoff] = "許可起飛",
        [SpecialCommand.CancelTakeoffClearance] = "取消起飛許可",
        [SpecialCommand.LineUpBehind] = "等落地機過後進跑道",
        [SpecialCommand.Orbit] = "原地轉一圈",
        [SpecialCommand.Answer] = "回應飛行員",
    };

    private readonly PopupMenu _fixes = new();
    private readonly PopupMenu _holdFixes = new();
    private readonly PopupMenu _orbitSides = new();
    private readonly List<string> _fixNames = new();
    private Aircraft? _target;

    public World World { get; init; } = null!;

    /// <summary>教學中：這一步要選的項目前面加箭頭。</summary>
    public TutorialRun? Tutorial { get; init; }

    public override void _Ready()
    {
        foreach (var menu in new[] { this, _fixes, _holdFixes, _orbitSides })
        {
            menu.AddThemeFontOverride("font", Fonts.Sans);
            menu.AddThemeFontOverride("font_separator", Fonts.Sans);
            menu.AddThemeFontSizeOverride("font_size", 15);
            menu.AddThemeFontSizeOverride("font_separator_size", 15);
        }

        // 航點清單照字母排序，位置固定。
        foreach (var fix in World.Airport!.Fixes.Select(f => f.Name).Order(StringComparer.Ordinal))
        {
            _fixes.AddItem(fix);
            _holdFixes.AddItem(fix);
            _fixNames.Add(fix);
        }

        _holdFixes.IndexPressed += i =>
        {
            if (_target is not null && World.Aircraft.Contains(_target) && SpecialCommands.IsAvailable(World, _target, SpecialCommand.Hold))
            {
                World.Issue(new HoldAt(_target.Callsign, _fixNames[(int)i])); // 項目文字教學時會加箭頭
            }
        };

        _orbitSides.AddItem("左轉一圈");
        _orbitSides.AddItem("右轉一圈");
        _orbitSides.IndexPressed += i =>
        {
            if (_target is not null && World.Aircraft.Contains(_target) && SpecialCommands.IsAvailable(World, _target, SpecialCommand.Orbit))
            {
                World.Issue(new Orbit(_target.Callsign, i == 0 ? TurnDirection.Left : TurnDirection.Right));
            }
        };

        _fixes.IndexPressed += i =>
        {
            if (_target is not null && World.Aircraft.Contains(_target))
            {
                World.Issue(new ProceedDirect(_target.Callsign, _fixes.GetItemText((int)i)));
            }
        };

        AddSeparator();
        foreach (var command in SpecialCommands.MenuOrder)
        {
            if (command == SpecialCommand.ProceedDirect)
            {
                AddSubmenuNodeItem(Labels[command], _fixes, (int)command);
            }
            else if (command == SpecialCommand.Hold)
            {
                AddSubmenuNodeItem(Labels[command], _holdFixes, (int)command);
            }
            else if (command == SpecialCommand.Orbit)
            {
                AddSubmenuNodeItem(Labels[command], _orbitSides, (int)command);
            }
            else
            {
                AddItem(Labels[command], (int)command);
            }
        }

        IdPressed += id =>
        {
            // 選單開著時模擬照跑，打開時能用的項目現在不一定還能用。
            if (_target is null || !World.Aircraft.Contains(_target) || !SpecialCommands.IsAvailable(World, _target, (SpecialCommand)id))
            {
                return;
            }

            string cs = _target.Callsign;
            string runway = _target.ApproachRunway?.Id ?? _target.Pilot.Approach?.Commanded ?? World.ActiveRunway!.Id;
            Command? command = (SpecialCommand)id switch
            {
                SpecialCommand.ResumeOwnNavigation => new ResumeOwnNavigation(cs),
                SpecialCommand.ClearedIlsApproach => new ClearedApproach(cs, World.ActiveRunway!.Id),
                SpecialCommand.ClearedToLand => new ClearedToLand(cs, runway),
                SpecialCommand.ContinueApproach => new ContinueApproach(cs, runway),
                SpecialCommand.GoAround => new GoAround(cs),
                SpecialCommand.LineUpAndWait => new LineUpAndWait(cs),
                SpecialCommand.ClearedForTakeoff => new ClearedForTakeoff(cs),
                SpecialCommand.CancelTakeoffClearance => new CancelTakeoff(cs),
                SpecialCommand.Answer => new AcknowledgeCheckIn(cs),
                SpecialCommand.LineUpBehind when SpecialCommands.LandingTraffic(World, _target) is { } traffic => new LineUpBehind(cs, traffic.Callsign),
                _ => null,
            };
            if (command is not null)
            {
                World.Issue(command);
            }
        };
    }

    public void Open(Aircraft aircraft, Vector2 at)
    {
        _target = aircraft;
        SetItemText(0, aircraft.Callsign);
        SetItemAsSeparator(0, true);
        Refresh();
        Popup(new Rect2I((Vector2I)at, Vector2I.Zero));
    }

    // 選單開著時模擬照跑：跑道淨空了，「許可落地」要跟著亮起來，不用關掉重開。
    public override void _Process(double delta)
    {
        if (Visible && _target is not null && World.Aircraft.Contains(_target))
        {
            Refresh();
        }
    }

    private void Refresh()
    {
        var aircraft = _target!;
        var expect = Tutorial?.Expecting is { } e && e.Callsign == aircraft.Callsign ? e : null;
        foreach (var command in SpecialCommands.MenuOrder)
        {
            int index = GetItemIndex((int)command);
            bool available = SpecialCommands.IsAvailable(World, aircraft, command);
            SetItemDisabled(index, !available);
            bool wanted = command switch
            {
                SpecialCommand.ClearedIlsApproach => expect?.Approach == true,
                SpecialCommand.ClearedToLand => expect?.Landing == true,
                SpecialCommand.ClearedForTakeoff => expect?.Takeoff == true,
                SpecialCommand.Hold => expect?.HoldFix is not null,
                SpecialCommand.ResumeOwnNavigation => expect?.Resume == true,
                _ => false,
            };
            // 跑道沒淨空時寫出是誰擋著，玩家才知道要等什麼。
            string reason = command == SpecialCommand.ClearedToLand && !available
                && aircraft.Pilot.Approach is { Phase: not (ClearancePhase.Unable or ClearancePhase.SayAgain or ClearancePhase.NoResponse) }
                && SpecialCommands.LandingBlocker(World, aircraft) is { } blocker ? $"（{blocker}）"
                : command == SpecialCommand.LineUpBehind && available && SpecialCommands.LandingTraffic(World, aircraft) is { } traffic ? $"（{traffic.Callsign}）"
                : command == SpecialCommand.Answer && available ? $"（{AnswerText(aircraft.Pilot)}）"
                : "";
            string text = (wanted ? "▶ " : "") + Labels[command] + reason;
            if (GetItemText(index) != text)
            {
                SetItemText(index, text);
            }
        }

        for (int i = 0; i < _fixNames.Count; i++)
        {
            string text = (expect?.HoldFix == _fixNames[i] ? "▶ " : "") + _fixNames[i];
            if (_holdFixes.GetItemText(i) != text)
            {
                _holdFixes.SetItemText(i, text);
            }
        }
    }

    /// <summary>「回應」這一下會講什麼：報到回 radar contact；飛行員的要求，回應就是不批准（批准要給它要的指令）。</summary>
    public static string AnswerText(Pilot pilot) =>
        pilot.CheckInUnanswered ? "radar contact"
        : pilot.UnansweredCall?.ApprovedBy is not null ? "不批准；批准就直接給它要的指令"
        : pilot.UnansweredCall?.Reply is not null || pilot.UnansweredCall?.Answer?.Contains('{') == true ? "回答它"
        : "roger";
}

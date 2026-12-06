using System;
using Godot;

namespace AtcSim.Game;

/// <summary>
/// 只在畫面可能變了的那一幀重畫，其他幀什麼都不畫（搭配 project.godot 的 low_processor_mode：沒有東西要重畫時引擎就不送畫面給 GPU）。
/// 會變的時機：模擬走了一步（畫的東西全是整步的模擬時間）、暫停或倍速改了、換了一局、視窗大小、任何輸入（游標停在哪、拖面板），
/// 以及畫面自己說要再畫的（<see cref="Request"/>）：跟著真實時間動的脈動、淡出，或背景工作做完。
/// 使用者 2026-12-06：「有可能更省效能更省電嗎 我發現他在前台的時候 GPU 佔用率 稍高」。
/// </summary>
public partial class Redraw : Node
{
    private static bool _requested = true;
    private object? _lastKey;
    private Vector2 _lastSize;

    /// <summary>畫面上現在有什麼會變的狀態（Main 給）；和上一幀不同就重畫。</summary>
    public Func<object> Key { get; init; } = null!;

    /// <summary>
    /// 下一幀要重畫。從 _Draw 裡呼叫就是「還在動，下一幀再畫」（跟著真實時間的動畫）；
    /// 從別處呼叫就是狀態在輸入、模擬步以外的時候變了。
    /// </summary>
    public static void Request() => _requested = true;

    public override void _Ready()
    {
        ProcessPriority = int.MaxValue; // 排在所有節點之後：這一幀別的節點改了什麼都看得到
        GetWindow().WindowInput += _ => _requested = true; // 視窗收到的每個輸入，不管哪個節點吃掉
    }

    public override void _Process(double delta)
    {
        object key = Key();
        Vector2 size = GetViewport().GetVisibleRect().Size;
        if (!_requested && Equals(key, _lastKey) && size == _lastSize)
        {
            return;
        }

        _requested = false;
        _lastKey = key;
        _lastSize = size;
        QueueAll(GetTree().Root);
    }

    private static void QueueAll(Node node)
    {
        if (node is CanvasItem item)
        {
            item.QueueRedraw();
        }

        foreach (Node child in node.GetChildren())
        {
            QueueAll(child);
        }
    }
}

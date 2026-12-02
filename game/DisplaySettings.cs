using System;
using System.Globalization;
using Godot;

namespace AtcSim.Game;

/// <summary>
/// 介面縮放。實際縮放 = 螢幕倍率（Retina 為 2）× 玩家設定的介面大小。
/// 視窗大小不影響文字與符號大小，視窗越大只是看得到越多地圖。
///
/// 介面大小存在 user://settings.cfg；⌘= 放大、⌘- 縮小、⌘0 還原，和瀏覽器一樣。
/// 啟動參數 --ui-scale=1.25 可暫時覆寫，不會寫回設定檔。
/// </summary>
public partial class DisplaySettings : Node
{
    private const string Path = "user://settings.cfg";
    private static readonly double[] Steps = { 0.75, 0.9, 1.0, 1.1, 1.25, 1.5, 1.75, 2.0, 2.5, 3.0 };

    private double _uiScale = 1.0;

    public string? UiScaleOverride { get; init; }

    public override void _Ready()
    {
        var config = new ConfigFile();
        if (config.Load(Path) == Error.Ok)
        {
            _uiScale = Math.Clamp(config.GetValue("display", "ui_scale", 1.0).AsDouble(), Steps[0], Steps[^1]);
        }

        if (UiScaleOverride is { } s)
        {
            _uiScale = double.Parse(s, CultureInfo.InvariantCulture);
        }

        Apply();
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (@event is not InputEventKey { Pressed: true } key || !key.IsCommandOrControlPressed())
        {
            return;
        }

        bool handled = true;
        switch (key.Keycode)
        {
            case Key.Equal or Key.Plus: Step(1); break;
            case Key.Minus: Step(-1); break;
            case Key.Key0: Set(1.0); break;
            default: handled = false; break;
        }

        if (handled)
        {
            GetViewport().SetInputAsHandled();
        }
    }

    public double UiScale => _uiScale;

    /// <summary>放大（+1）或縮小（-1）一級，存進設定檔。設定頁的按鈕和 ⌘= ⌘- 共用。</summary>
    public void Step(int direction)
    {
        int current = Array.FindIndex(Steps, v => v >= _uiScale - 1e-6);
        Set(Steps[Math.Clamp(current + direction, 0, Steps.Length - 1)]);
    }

    private void Set(double value)
    {
        _uiScale = value;
        Apply();
        Save();
    }

    private void Apply()
    {
        var window = GetWindow();
        window.ContentScaleFactor = (float)(DisplayServer.ScreenGetScale(window.CurrentScreen) * _uiScale);
    }

    private void Save()
    {
        var config = new ConfigFile();
        config.Load(Path);
        config.SetValue("display", "ui_scale", _uiScale);
        config.Save(Path);
    }
}

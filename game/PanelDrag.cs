using System;
using System.Collections.Generic;
using Godot;

namespace AtcSim.Game;

/// <summary>
/// 面板拖曳：按住面板的把手（進度條架的標題列、整個下滑道剖面）拖到別處，放開時存進 user://settings.cfg 的 [layout]。
/// 存的是「離預設位置多遠」，不是絕對座標：靠右、靠下的面板在視窗變大、⌘= 縮放後仍貼著原本那一側。
/// 畫的時候把位移夾在畫面內，視窗縮小後也拉得回來。設定頁「面板位置還原」清掉全部。
/// 教學一律用預設位置（<see cref="Enabled"/> = false）：教學文字說的是「左側」「右上角」。
/// </summary>
public sealed class PanelDrag
{
    private const string Path = "user://settings.cfg";
    private const string Section = "layout";
    private static Dictionary<string, Vector2>? _offsets;

    private readonly string _id;
    private Vector2? _grab;
    private Rect2 _anchor;
    private Vector2 _screen;
    private Vector2 _mouse = new(-1, -1);

    public PanelDrag(string id) => _id = id;

    public bool Enabled { get; init; } = true;

    /// <summary>這次畫面上把手的範圍（已加上位移）。</summary>
    public Rect2 Handle { get; private set; }

    public bool Dragging => _grab is not null;

    /// <summary>有沒有面板離開預設位置（設定頁用來決定還原鈕要不要亮）。</summary>
    public static bool AnyMoved => Offsets.Count > 0;

    /// <summary>每次畫之前呼叫：anchor 是面板在預設位置時把手的範圍，要整塊留在畫面內（上方資訊列之下）。回傳要加在面板上的位移。</summary>
    public Vector2 Begin(Rect2 anchor, Vector2 screen)
    {
        _anchor = anchor;
        _screen = screen;
        Vector2 offset = Clamped(Enabled && Offsets.TryGetValue(_id, out var o) ? o : Vector2.Zero);
        Handle = new Rect2(anchor.Position + offset, anchor.Size);
        return offset;
    }

    /// <summary>從 _UnhandledInput 呼叫：在把手上按下左鍵就開始拖。回傳 true 表示吃掉這個事件。</summary>
    public bool Press(InputEvent @event)
    {
        if (!Enabled || @event is not InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left } press || !Handle.HasPoint(press.Position))
        {
            return false;
        }

        _grab = press.Position - (Handle.Position - _anchor.Position);
        return true;
    }

    /// <summary>從 _Input 呼叫：拖動中跟著游標，放開時存檔。回傳 true 表示吃掉這個事件（雷達不要拿去平移）。</summary>
    public bool Track(InputEvent @event)
    {
        if (@event is InputEventMouseMotion hover)
        {
            _mouse = hover.Position;
        }

        if (_grab is not { } grab)
        {
            return false;
        }

        switch (@event)
        {
            case InputEventMouseMotion motion:
                Offsets[_id] = Clamped(motion.Position - grab);
                return true;
            case InputEventMouseButton { Pressed: false, ButtonIndex: MouseButton.Left } release:
                _grab = null;
                Vector2 final = Clamped(release.Position - grab);
                if (final == Vector2.Zero)
                {
                    Offsets.Remove(_id);
                }
                else
                {
                    Offsets[_id] = final;
                }

                Save();
                return true;
            default:
                return false;
        }
    }

    /// <summary>把手右端的六個點：告訴玩家這裡可以拖。游標停在把手上、拖動中變亮。</summary>
    /// <param name="centerY">點的垂直中心，預設是把手的中間（整個框都是把手時，傳標題列的高度）。</param>
    public void DrawGrip(CanvasItem canvas, float? centerY = null)
    {
        if (!Enabled)
        {
            return;
        }

        bool lit = Dragging || Handle.HasPoint(_mouse);
        var color = new Color("8fa6bf") with { A = lit ? 0.95f : 0.4f };
        Vector2 at = new(Handle.End.X - 16, (centerY ?? Handle.Position.Y + Handle.Size.Y / 2) - 6);
        for (int row = 0; row < 3; row++)
        {
            for (int col = 0; col < 2; col++)
            {
                canvas.DrawCircle(at + new Vector2(col * 6, row * 6), 1.6f, color);
            }
        }
    }

    /// <summary>全部面板回到預設位置。遊戲中從設定頁按下，回到遊戲就已經歸位（每次畫都重讀）。</summary>
    public static void ResetAll()
    {
        Offsets.Clear();
        Save();
    }

    private Vector2 Clamped(Vector2 o) => new(
        Math.Max(-_anchor.Position.X, Math.Min(o.X, _screen.X - _anchor.End.X)),
        Math.Max(Hud.BarHeight - _anchor.Position.Y, Math.Min(o.Y, _screen.Y - _anchor.End.Y)));

    private static Dictionary<string, Vector2> Offsets
    {
        get
        {
            if (_offsets is null)
            {
                _offsets = new Dictionary<string, Vector2>();
                var config = new ConfigFile();
                if (config.Load(Path) == Error.Ok && config.HasSection(Section))
                {
                    foreach (string key in config.GetSectionKeys(Section))
                    {
                        _offsets[key] = config.GetValue(Section, key).AsVector2();
                    }
                }
            }

            return _offsets;
        }
    }

    private static void Save()
    {
        var config = new ConfigFile();
        config.Load(Path);
        if (config.HasSection(Section))
        {
            config.EraseSection(Section);
        }

        foreach (var (key, value) in Offsets)
        {
            config.SetValue(Section, key, value);
        }

        config.Save(Path);
    }
}

# atc-sim

寫實的航空管制遊戲，目標平台 macOS。

設計決策見 [docs/design.md](docs/design.md)。試玩說明與待回饋的問題見 [docs/playtest-notes.md](docs/playtest-notes.md)。

## 開發環境

- .NET SDK 11（`brew install --cask dotnet-sdk`）
- Godot 4.7 .NET 版（`brew install --cask godot-mono`，一般版不支援 C#）
- 無線電語音模型（選用，約 100 MB）：`tools/fetch-voice.sh` 下載到 `voices/`。沒有的話改用系統語音，沒有無線電效果。

## 常用指令

```bash
dotnet test atc-sim.slnx          # 跑模擬核心的測試
dotnet build atc-sim.slnx         # 編譯核心與遊戲
dotnet build game/AtcSim.csproj && /Applications/Godot_mono.app/Contents/MacOS/Godot --path game   # 執行遊戲
```

直接用 Godot 執行不會重新編譯 C#，改過程式要先 `dotnet build`。執行後在開始畫面選交通量，第一次玩建議先選教學。

用編輯器開啟：Godot 啟動後匯入 `game/project.godot`。

介面大小：遊戲中按 ⌘= 放大、⌘- 縮小、⌘0 還原，設定存在 `~/Library/Application Support/Godot/app_userdata/ATC Sim/settings.cfg`。

除錯用啟動參數（放在 `--` 之後，不是遊戲功能，完整清單見 `game/Main.cs`）。帶了就跳過開始畫面；
沒指定 `--level` 時用固定的 `demo` 情境：

```bash
# 直接開始中等交通量
/Applications/Godot_mono.app/Contents/MacOS/Godot --path game -- --level=medium
# 30 倍速執行，在模擬第 240、780 秒截圖後結束
/Applications/Godot_mono.app/Contents/MacOS/Godot --path game -- --sim-speed=30 --screenshots=240,780 --screenshot-dir=/tmp
# 截開始畫面後結束
/Applications/Godot_mono.app/Contents/MacOS/Godot --path game -- --start-screen --screenshot-dir=/tmp
# 直接開設定頁，開啟後第 4 秒（真實秒數）截圖後結束
/Applications/Godot_mono.app/Contents/MacOS/Godot --path game -- --settings --screenshots=r4 --screenshot-dir=/tmp
# 暫時以 1.5 倍介面大小執行，不寫回設定檔
/Applications/Godot_mono.app/Contents/MacOS/Godot --path game -- --ui-scale=1.5
# 固定亂數、強制複誦錯誤（--no-response=1 改成強制沒反應），並在模擬第 20 秒點 CAL101、第 22 秒點羅盤正北、第 24 秒點中心送出
/Applications/Godot_mono.app/Contents/MacOS/Godot --path game -- --seed=1 --readback-error=1 "--clicks=20:CAL101;22:~0,-150;24:~0,0"
# 直接開始第 3 課教學；教學會暫停模擬，所以點擊與截圖用 r 開頭的真實秒數，tut 是提示框的第一個按鈕
/Applications/Godot_mono.app/Contents/MacOS/Godot --path game -- --tutorial=3 --sim-speed=8 "--clicks=r3:tut;r5:tut" --screenshots=r2,r6 --screenshot-dir=/tmp
```

遊戲資料（機型、機場、情境）在 `data/`，以內嵌資源打包進 Sim，載入時會驗證引用關係。

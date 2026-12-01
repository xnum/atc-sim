# atc-sim

寫實的航空管制遊戲，目標平台 macOS。

設計決策見 [docs/design.md](docs/design.md)。

## 開發環境

- .NET SDK 11（`brew install --cask dotnet-sdk`）
- Godot 4.7 .NET 版（`brew install --cask godot-mono`，一般版不支援 C#）

## 常用指令

```bash
dotnet test atc-sim.slnx          # 跑模擬核心的測試
dotnet build atc-sim.slnx         # 編譯核心與遊戲
/Applications/Godot_mono.app/Contents/MacOS/Godot --path game   # 執行遊戲
```

用編輯器開啟：Godot 啟動後匯入 `game/project.godot`。

介面大小：遊戲中按 ⌘= 放大、⌘- 縮小、⌘0 還原，設定存在 `~/Library/Application Support/Godot/app_userdata/ATC Sim/settings.cfg`。

除錯用啟動參數（放在 `--` 之後，不是遊戲功能，完整清單見 `game/Main.cs`）：

```bash
# 30 倍速執行，在模擬第 240、780 秒截圖後結束
/Applications/Godot_mono.app/Contents/MacOS/Godot --path game -- --sim-speed=30 --screenshots=240,780 --screenshot-dir=/tmp
# 暫時以 1.5 倍介面大小執行，不寫回設定檔
/Applications/Godot_mono.app/Contents/MacOS/Godot --path game -- --ui-scale=1.5
# 固定亂數、強制複誦錯誤，並在模擬第 20 秒點 KTR101、第 22 秒點羅盤正北、第 24 秒點中心送出
/Applications/Godot_mono.app/Contents/MacOS/Godot --path game -- --seed=1 --readback-error=1 "--clicks=20:KTR101;22:~0,-150;24:~0,0"
```

遊戲資料（機型、機場、情境）在 `data/`，以內嵌資源打包進 Sim，載入時會驗證引用關係。

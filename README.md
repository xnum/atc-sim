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

## 文字試玩

不開 Godot，用文字指令玩一局正式遊戲（給模型試玩、或自己快速試規則）。每次執行從存檔接著玩，最後印出現在的局面；存檔和遊戲的 `save.json` 同一種格式，旁邊的 `.log` 記下每次的輸入和輸出。

```bash
tools/play.sh --session /tmp/g.json "new light 1"           # 開新的一局：交通量、種子
tools/play.sh --session /tmp/g.json map                      # 空域圖
tools/play.sh --session /tmp/g.json "CAL101 A030 S180 ILS" "wait 30"
tools/play.sh help                                           # 全部指令（src/Play/manual.md）
```

遊戲資料（機型、機場、情境）在 `data/`，以內嵌資源打包進 Sim，載入時會驗證引用關係。

## 授權

本專案以 GPL-3.0 授權，全文見 [LICENSE](LICENSE)。

用到的第三方元件：

| 元件 | 授權 | 備註 |
|---|---|---|
| Godot Engine | MIT | 遊戲引擎 |
| sherpa-onnx（NuGet `org.k2fsa.sherpa.onnx`） | Apache-2.0 | 語音合成 |
| piper-phonemize（NuGet `com.github.csukuangfj.piper.phonemize`），內含 espeak-ng | GPL-3.0-or-later | 音素轉換；整個專案用 GPL-3.0 就是因為它 |
| Piper `en_US-libritts_r-medium` 語音模型 | 訓練資料 LibriTTS-R 為 CC BY 4.0（<http://www.openslr.org/141/>） | 不在 repo 裡，由 `tools/fetch-voice.sh` 下載 |

字型用 macOS 系統字型，沒有附在 repo 裡。航空公司的代碼與通話代號只用來模擬無線電通話，商標屬於各航空公司；機場 ZKES 與其航點是虛構的。

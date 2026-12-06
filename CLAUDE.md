# atc-sim

建置、執行、除錯啟動參數見 README.md。測試：`dotnet test atc-sim.slnx`（約 15 秒，輸出只有幾行，直接跑）。

## 讀檔

- `docs/design.md` 約 3.4 萬字，幾乎每個 commit 都會改它，不要整份讀。先 `grep -n '^##' docs/design.md` 找小節，再用 Read 的 offset/limit 只讀那一段。
- 找某件事寫在哪，先看下面的分層，再 grep，不要逐檔讀。
- 改 design.md 時只寫現在的做法、理由、日期和使用者原話；被取代的舊做法不留（git log 有）。

## 分層

- `src/Sim`：無頭模擬核心，所有規則都在這裡，有測試。`game/`：Godot 畫面，只讀 World、送 Command，不放規則。
- `Pilot.cs`：管制員指令的無線電流程（排隊 → 講出去 → 複誦 → 執行），含複誦錯誤。`Pilot.Initiative.cs`：飛行員自己的判斷與主動發話（報到、要求、緊急通報、進場監控與自行重飛、條件式進跑道）。`Clearance.cs`：指令欄位的型別與階段，畫面也用。`Chatter.cs`：生活感的閒聊什麼時候能講、文字怎麼填（文字在 `data/chatter.json`）。
- `Aircraft.cs`：飛行性能、自動駕駛、ILS 截獲、能量（下降與減速互搶）。
- `World.cs`：每一步的順序、頻率占用、生成與移除飛機、事件。
- `Phraseology.cs`：所有英文用語（指令與複誦）。`RadioSpeech.cs`：把字幕改寫成語音念法。
- `SpecialCommands.cs`：右鍵選單每一項什麼時候能用。`Commands.cs`：指令 record。
- `Tutorial.cs`：教學課程。`Tips.cs`：正式遊戲裡第一次碰到某件事時的說明。
- `data/`：機型、航空公司、機場、情境、閒聊 JSON，內嵌進 Sim，載入時驗證。
- `src/Play`：文字試玩（不開 Godot 玩一局，給模型試玩）。`Orders.cs` 把文字變成遊戲同樣能下的指令，`Report.cs` 把畫面上的東西寫成文字，`manual.md` 是給玩家的說明。

## 加一個無線電指令或欄位時要改的地方

`Commands.cs` → `Clearance.cs` 加型別 → `Pilot` 的 `Queue`／`Transmit`／`ReadBack`／`Execute`→ `Phraseology.Instruction`／`Readback` → 念法特殊時改 `RadioSpeech` → 面板 `game/CommandPanel.cs` 或右鍵 `SpecialCommands` 加 `game/CommandMenu.cs` → 標籤與進度條 `game/ClearanceText.cs` → 文字試玩 `src/Play/Orders.cs` 的文字指令、`Report.cs` 的顯示、`manual.md` → 測試 → `docs/design.md` 對應小節 → 在遊戲裡教（教學步驟或 Tip），不要加到 `game/HelpText.cs`。

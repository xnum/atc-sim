# 真實管制通話對照（2026-12-05）

使用者要求「實際去搜集 ATC transcript，看看可以怎麼改進遊戲」。這份記錄讀了哪些逐字稿、看到什麼、和遊戲差在哪裡。只引短句，原始資料沒有放進 repo。

## 讀了什麼

| 來源 | 內容 | 怎麼讀的 |
|---|---|---|
| ATCO2 test set 1h（Hugging Face `Jzuluaga/atco2_corpus_1h`） | 871 句真實錄音的人工逐字稿：蘇黎世、雪梨、布拉格、伯恩、布爾諾、布拉提斯拉瓦的塔台與進近 | datasets-server API 讀全部文字，自己統計 |
| NTSB AIR-26-02 附錄 C | 2025-01-29 華盛頓 DCA 塔台約 18 分鐘的完整通話，含被蓋台的標記 | 子代理讀全文；我抽查了頻率占用數字和 "traffic departs prior to your arrival" |
| NTSB AAR-91/04 附錄 D | 1990 紐約進近（Final Vector 席位）與 JFK 塔台 | 子代理讀全文；我抽查了進場許可那句 |
| 日本國交省公布的羽田塔台通話（2024-01-02） | 約 4 分鐘，書面簡寫（"wind 320/7"、"No.2"） | 子代理讀全文；我抽查了 JAL516、JAL166 幾句 |
| Colgan 3407 Buffalo 進近（部落格聽打）、Midway 塔台（NATCA 剪輯稿） | 非官方或剪輯過 | 子代理讀，沒和錄音對過，只當旁證 |

讀不到的：JFK 2023、Austin 2023 只有事故報告的敘述，沒有完整逐字稿；Asiana 214、UPS 1354 的卷宗、VASAviation 沒拿到；幾個網站回 403。

限制：

- ATCO2 是很多段錄音各剪幾句，能看用語和一句多長，看不出頻率節奏（占用、蓋台）。節奏只有 DCA 那份連續稿能看。
- ATCO2 以歐洲 ICAO 用語為主，加上雪梨；NTSB 那幾份是美國 FAA 用語。兩邊有差的地方另外標出來。
- 「語料裡沒看到」只代表 871 句裡沒有，不代表現實不會說。

## 每個地方都看得到的（結構性）

### 1. 到場機進頻率先報到

每一份都有，遊戲沒有（design.md「語音」一節記錄過「到場機進來不報到」）。

- 「Avensa 520 with Yankee at niner thousand」→「Avensa 520 New York approach … proceed direct Deer Park expect an ILS 22L Kennedy altimeter 2969」（紐約）
- 「passing 2500 climbing 5000」→「Praha radar identified climb flight level 160」（布拉格，離場報到）
- 「Colgan 3407 twelve for eleven thousand with romeo」（Buffalo）
- 塔台這邊也一樣：「tower good afternoon emirates 9242 cleared ILS 34L seven miles final」→「continue approach」（雪梨），DCA「United 1531's with you just inside KATRN」。

管制員要回話（radar contact／identified，常順便給下一個指令或 expect）。遊戲的玩家兼任進近和塔台，所以塔台報到可以省，到場機第一次進頻率的報到省不了。

### 2. 航向、高度、ILS 許可併成一句

- 「Eurowings 7AB turn right heading 210 cleared ILS approach runway 24 report established」（布拉格，三句 ILS 許可都帶航向）
- 「US Air 117 turn left heading 250, you're one five miles from the outer marker, maintain two thousand until established localizer, cleared ILS 22L」（紐約 1990）
- 「Colgan 3407 three miles from KLUMP turn left heading 260, maintain 2300 until established localizer, cleared ILS approach runway 23」（Buffalo 2009）
- 歐洲常把下降也併進來：「descend to 4000 feet cleared RNP approach runway 14 report established」（伯恩）

遊戲：面板送出航向、高度、速度是一句；「許可 ILS 進場」是右鍵另一個指令。頻率空著時面板一送就講出去，ILS 許可只能再講一句（只有剛好排隊時才會併在一起，`Pilot.Queue`）。也沒有「maintain 3000 until established on the localizer」這段。

### 3. 起飛、進跑道帶理由，緊的時候催

- 「Jazz 789 traffic on three to four mile final runway one line up and wait be ready to go」（DCA）
- 「American 1630 winds … traffic two mile left base runway 33 no delay runway one cleared for immediate takeoff」（DCA）
- 「runway one cleared to land traffic departs prior to your arrival」（DCA，這句在落地許可裡出現很多次）
- 歐洲的條件式：「United 135 behind Lufthansa line up runway 28 behind」「Swiss 332 behind Challenger line up 28 behind」（蘇黎世）

遊戲：進跑道等待、許可起飛都是固定一句，飛行員反應速度固定。沒有「立刻起飛」「條件式進跑道」可以用來擠空檔。

### 4. 落地、起飛許可帶風

| 塔台 | cleared to land | 有帶風 | 起飛許可 | 有帶風 |
|---|---|---|---|---|
| 蘇黎世 | 14 | 10 | 10 | 7 |
| 布拉格 | 4 | 2 | 0 | 0 |
| 雪梨 | 28 | 3 | 1 | 0 |
| DCA（NTSB） | 每一句都帶，含陣風 | | | |

雪梨幾乎不帶（澳洲靠 ATIS 和第一次聯絡時給）。遊戲沒有風的模型；風向改變換跑道已列在 design.md「之後的方向」。

### 5. 速度管制講明到哪裡為止

- 「reduce speed 160 knots till four DME」（布拉格）、「speed maximum 160 knots」、「no speed restrictions」→「free speed」
- 「maintain 100 knots or greater until four miles」（伯恩）
- 「if able just keep your speed up exiting the runway, traffic will roll right behind you」（DCA）、「reduce minimum approach speed」（羽田）

遊戲：給的速度一律維持到 5 海浬（`Ils.SpeedReductionNm`），之後飛行員自己減到進場速度；這個「到 5 海浬」沒講出來，也不能改。

### 6. 次序與間隔資訊

- 「you're number five」「number three following 727 traffic on a niner mile final」（紐約）
- 「JAL166 … No.2, runway 34R continue approach」（羽田）
- 「be number two for departure follow that American」（DCA）
- 飛行員主動問：「What's the spacing on the traffic ahead」→「Heavy jet eight miles」（紐約）

遊戲現在有玩家排的落地順序（到場進度條），但無線電上不講。

## 頻率節奏

- 語速：ATCO2 布拉格、蘇黎世、雪梨等 IFR 塔台與進近 438 句，每秒 3.1 字（中位數；四分位 2.6–3.5）。字數算法和遊戲一樣，數字一位一個字。遊戲 `data/pilot.json` 的 `speechWordsPerSec` 是 2.5，同一句話在遊戲裡占頻率約多兩成半。錄音片段頭尾可能帶一點靜音，真實語速只會更快。
- 一句多長：ATCO2 全部 871 句中位數約 3.8 秒，九成在 6.8 秒以內。
- 占用率：DCA 管制員平均每分鐘 4.5 次發話，出事前 3 分鐘升到 7.7 次；18 分鐘裡頻率有人講約 49%（NTSB）。遊戲重交通量測過約 58%（design.md「頻率占用」）。數字接近，但遊戲靠的是講得慢，不是話多：真實頻率上報到、交接、交通資訊這些遊戲沒有的話占了不少。
- 蓋台：DCA 稿裡有「transmission stepped on by simultaneous transmission」「cut off by next tower transmission」，報到被蓋掉要叫兩、三次。忙的時候管制員回「Muscle 7 stand by」，空了再「say request」。
- 複誦常常縮短：「one six zero speed bird 855」「two one zero cleared for the ILS 24」，有時只回呼號。管制員自己也會講錯再更正（「expect a VOR runway 13 correction expect an ILS 22L」）。

## 遊戲用語和真實的差異

- 「4 miles final, request landing clearance」：871 句裡沒有出現 request landing clearance。真實是飛行員對準後跟塔台報到（「established ILS 34L」「seven miles final」），塔台回 continue approach 或直接許可。短五邊還沒拿到許可時，我記得常見的說法是「confirm cleared to land?」，但這次讀的逐字稿裡沒有這句，沒有出處。
- 美國 FAA 和 ICAO 混用：遊戲原本用「descend and maintain」（FAA，紐約、DCA、Buffalo 都這樣說），又用「holding point」（ICAO；FAA 說 holding short）。歐洲語料是「descend flight level 100」「descend to 4000 feet」。2026-12-05 使用者決定統一成 ICAO（亞洲大多照 ICAO），見 design.md「真實性」。

## 建議（依「會不會多一個要玩家判斷的東西」排序）

每一個字都占頻率時間，只增加通話量、不增加判斷的，排在後面。

1. **航向＋高度＋ILS 許可一句講完**（2026-12-05 已做：指令面板標題列的「許可 ILS 05」）。真實管制員每架到場機都這樣講；遊戲現在要講兩句，頻率忙時多一句就多一次排隊。做法可以是面板上多一個「許可 ILS」的選項，跟航向、高度一起送出，講成「turn left heading 020, maintain 3000 until established on the localizer, cleared ILS approach runway 05」。小，馬上能感覺到差別。
2. **到場機報到，要管制員回**（2026-12-05 已做，見 design.md「到場機報到」；語速也改成每秒 3 字）。每一份逐字稿都有。到場機進來時講「Approach, Dynasty 101, descending 11000, SENDA arrival」，玩家對它下的第一個指令就算回應（radar contact 加上指令）；沒回應一段時間再叫一次。頻率會更忙，配合把語速調到每秒 3 字左右，總占用率大概不變，但組成更像真的。語速這點和 12-02 的試聽決定衝突（每秒 3 字當時覺得太快才改成 2.5），問過使用者後改成每秒 3 字。
3. **「立刻起飛」與帶理由的進跑道**（2026-12-05：條件式進跑道已做，見 design.md「離場、跑道」；立刻起飛量過沒有可省的時間，沒做）。`cleared for immediate takeoff` 讓飛行員反應延遲變短、滑跑更早開始；`line up and wait, traffic X mile final` 只是講法。條件式進跑道（「behind landing traffic, line up and wait behind」）讓等待點上的飛機在到場機落地後自己進跑道，省一次通話，是單跑道混合運轉的實用工具。
4. **速度講到哪裡為止**（2026-12-05 已做：面板速度帶下方「到 4nm」，見 design.md「指令面板」。量到的好處不大：B738、A333 每架省約 2–5 秒，AT72 160 節約 10 秒；能守到 4 海浬的最高速度也變低）。速度帶旁加「到 4 海浬／到 5 海浬」，或右鍵「保持速度到 4 海浬」，講成「160 knots until 4 miles final」。給玩家多一個壓縮五邊間隔的工具。
5. **次序號碼**（2026-12-05 已做：continue approach 前面講「number 2」）。落地許可或 continue approach 時帶「number 2」，從到場進度條上的順序來。純用語，便宜，但多占頻率。
6. **蓋台**。design.md 已列為沒做。真實會發生，但對玩家來說是隨機懲罰，排後面。
7. **風、QNH、ATIS 代號**（2026-12-05 使用者要先做，為了沉浸感；只講不影響飛行，見 design.md「風、QNH、ATIS、次序號碼」）。真實的落地、起飛許可多半帶風，但沒有風的模型就只是多講幾個字；等做「風向改變換跑道」時一起做。
8. **用語修正**：「request landing clearance」已改成「4 miles final runway 05」（2026-12-05，照雪梨錄音的報位置）。FAA／ICAO 用語要統一成哪套，還沒有東亞進近的逐字稿可以對照，待使用者決定。

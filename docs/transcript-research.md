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

# 生活感的非例行通話（2026-12-06）

使用者：「要不要來讓他們穿插一些莫名其妙比較有生活感或真實感的對話 幫我上網找更多 transcript 看看能怎麼加 我預期是有 100 種隨機事件」。兩個子代理分頭查，這裡記下讀了什麼、找到哪些類別，以及哪些沒有出處。只記改寫過的說法和出處位置。

## 讀了什麼

| 來源 | 怎麼讀的 | 可信度 |
|---|---|---|
| ATCO2 test set 1h（同上一份，871 句） | 子代理逐句讀，挑出非例行的句子，記下列 id（例：`LSZB_BERN_Approach_20210414_134643-A`） | 真實錄音的人工逐字稿 |
| 英國 CAA CAP 413 第 24 版（2026-07 生效） | 全文 | 官方用語，部分是英國獨有 |
| ICAO Doc 4444 第 16 版（瑞士 BAZL 放的版本） | 第 4、6、12、15 章、附錄 5 | 官方用語 |
| 香港 eAIP GEN 3.5（AIRAC 12/26） | 風切、亂流警告逐字對過 | 官方 |
| FAA JO 7110.65X（2017，SKYbrary 放的舊版） | 只在 ICAO 沒有時用 | 美國用語，非現行版 |
| Eurocontrol 用語參考、通訊簡報 4、SKYbrary 頻率阻塞、雷射 | 讀全文 | 官方或業界 |
| 新聞（CNN、CBS、Fox、NBC、onemileatatime、avweb）、LiveATC 論壇標題、airlinepilotforums、AOPA | 引述真實錄音的新聞與軼事 | 次一級：沒有聽原始錄音 |

讀不到的：ICAO Doc 9432（404）、新加坡 CAAS MOS（404）、台灣民航局 ATP-88／ATMP（找不到官方檔）、SKYbrary 的雷射、鳥擊、尾流文章（404 或被擋）、現行 FAA 7110.65 網頁（403）、VASAviation（沒有逐字稿）、Reddit r/ATC（搜不到）、Flying 雜誌專欄（付費牆）。

## 找到的類別（約 130 種，去掉重複和遊戲已有的）

- **頻率本身**：兩人同時講互蓋、卡住的麥克風（20–60 秒只有噪音）、駕駛艙私下對話漏到頻率上、客艙廣播按錯鍵講到塔台頻率、叫錯單位報到、聽不清楚的電台（「station calling Kestrel, say again callsign」）、呼號相似聽錯別架的指令、讀度差要求重講、講一半「standby」。ATCO2 Sion：「station calling please pass your message」。
- **問候與人情**：ATCO2 航空公司電台裡 hello / good morning / good day / bye 合計約兩成的句子；本地語言問候占 6.6%（布拉格「dobrý den」、蘇黎世「grüezi」）。感謝捷徑（伯恩：「we appreciate the shortcut」）、節日問候、機長生日、機長最後一趟退休（新聞報過好幾次，其他機組跟著道賀）、管制員最後一班、閒聊球賽、匿名學貓叫（DCA，新聞）。
- **天氣與乘坐**：亂流與結冰報告（Doc 4444 4.12.3：中度以上必須報）、管制員轉告後機、要求換高度避亂流（語音用語 ICAO 沒有，只有資料鏈）、要求偏航避雷雨（ICAO 語音用語沒有，FAA「deviation approved」）、短五邊風切報告（「loss of 15 knots at 500 feet」，香港 AIP 有地面風切警告用語）、要求風況。
- **危害**：雷射照射（新聞：波士頓 2025）、無人機（CAP 413 9.4「VISUAL WITH (description)」）、氣球或不明物、鳥群與鳥擊（離場鳥擊要求檢查跑道）、跑道上有動物（JFK 烏龜，新聞）、跑道上有碎片、輪胎掉落、TCAS RA（Doc 4444 12.3.1.2：「TCAS RA」→「ROGER」，找不到真實錄音）、尾流遭遇（沒有標準用語）、在 121.5 聽到 ELT。
- **客艙**：生病乘客要求救護車在機門等（非緊急；不要用「PAN PAN MEDICAL」，那是日內瓦公約的醫療運輸，CAP 413 8.14）、鬧事乘客要求警察（新聞：AA1775）、乘客分娩要求優先（新聞：Caribbean BW005，2026-04）、組員在亂流中受傷。
- **飛行員要求與詢問**：時間（Doc 4444 12.3.4.6「REQUEST TIME CHECK」）、風、QNH、次序、追蹤距離、確認落地許可（AC759 SFO 2017 後常被提起）、要求某出口脫離、要求轉圈或延長五邊完成檢查單（ATCO2 伯恩：「request orbit to the right for spacing」）、要求高速或低速、要求目視進場、要求別條跑道（ATCO2 布拉格：「any chance of runway 24」）、要求轉彎或跑道航向、要求交叉口起飛、還沒準備好（「need two minutes」沒有標準用語，ICAO 是「REPORT WHEN READY」）。
- **救護與特殊航班**：空中救護要求優先（ATCO2 蘇黎世 Rega）、校驗機反覆飛 ILS（ATCO2 Sion「NAV CHECKER 511」）。

## 沒有標準用語的（照 Doc 4444 12.2.1 用一般英語，遊戲裡不能說成是標準用語）

鳥擊、雷射、尾流遭遇的飛行員報告；「caution similar callsign」；卡住的麥克風；鬧事乘客；除冰或「need two minutes」；為了燒油或做檢查單要求等待；要求特定出口；要求跑道航向；要求避天氣的語音用語。

## 沒找到真實錄音、只有用語或軼事的

TCAS RA 的真實錄音；陽光刺眼換跑道；問雲頂雲底；組員在亂流中受傷；要求調暗進場燈；「great job today」。只有小飛機或 121.5 的：單飛恭喜、「Millennium Falcon」呼號、拖廣告布條。

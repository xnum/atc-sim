namespace AtcSim.Game;

/// <summary>開始畫面與說明視窗共用的說明文字。</summary>
public static class HelpText
{
    public static readonly string[] Controls =
    {
        "左鍵點飛機　　指令面板：航向、高度、速度。點中心飛機送出，點面板外取消",
        "右鍵點飛機　　特殊指令：ILS 進場、直飛、落地、重飛、進跑道、起飛",
        "左鍵拖曳空白　平移地圖　　右鍵拖曳空白　量距離方位",
        "滾輪 / 觸控板　縮放地圖　　⌘= ⌘- ⌘0　介面大小",
    };

    public static readonly string[] Rules =
    {
        "到場：引導到五邊，許可 ILS 進場，建立後許可落地。沒有落地許可，飛行員到決斷高度會自己重飛",
        "切入角太大會衝過 localizer；到 1000 呎時太高、太快或沒對準，會不穩定重飛",
        "隔離：水平 3 海浬或垂直 1000 呎。五邊尾流：Heavy 之後 Medium 5 海浬、Heavy 4 海浬",
        "離場：右鍵等待點的飛機，進跑道等待 → 許可起飛。跑道上一次只能有一架",
        "飛行員可能複誦錯：標籤與面板上實心的值是他念回來的，和你說的不同就要糾正",
        "標籤：空心 = 說了還沒回；白色 = 剛複誦；紅色抖動 = Unable；淡出 = Say again；閃紅 = STCA",
    };
}

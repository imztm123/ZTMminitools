# 深宮引路人 DDH 台服版

**台服 1.0.3.7 · Dalamud API 13 · .NET 9**

## 安裝

在台服 Dalamud 的自訂外掛庫加入下方網址，儲存並重新整理，搜尋「深宮引路人台服版」。

https://raw.githubusercontent.com/imztm123/ZTMminitools/main/DeepDungeonHelper-TW/pluginmaster.json

國服、國際服及台服共用同一個外掛識別名稱。每個啟動器設定檔只啟用對應的安裝源。若先前透過開發者模式載入測試版，請先停用該副本，保留設定檔。

[下載台服安裝包](DeepDungeonHelper-v1.0.3.7-tw.zip) · [共用原始碼](../DeepDungeonHelper/src) · [GPLv3 授權](../DeepDungeonHelper/LICENSE)

## 使用

- 輸入 /ddh 開啟主介面。自動探索需要 Palantir 及支援的輸出外掛。前往入口請選「常規移動」，並準備 Navex 或 vnavmesh。
- 快速傳送在台服尚未開放。若匯入其他區服的設定後看到不支援提示，請在「設定 → 探索設定」選回常規移動。
- 朝聖交錯路依遊戲資料開放。天之御柱的多燈籠判斷會先核對當次轉層結果。資料不足時沿用原本的路線。
- 「設定 → 截圖模式」可綁定快捷鍵。請等畫面更新後再截圖，並另行檢查隊伍列表、目標欄及其他外掛。
- 「尋寶 → 寶箱選擇」可設定單人挖寶時先開完勾選的寶箱。滿倉無法處理、無法到達或重試用盡的寶箱會跳過。
- 「輔助 → 自動位移」只在沒有啟動自動探索時可調整。手動遊玩時僅在首領戰鬥中協助走位，普通樓層、開怪與輸出由玩家負責。

## 驗證

已通過台服 API 13 離線測試及組件引用檢查。首度使用請先在低樓層確認運作情況。遇到異常請附上版本、迷宮、樓層及外掛匯出的日誌。

本專案免費開源，原作者為 [transparent-duck](https://github.com/transparent-duck/NewFolder3)。[透過 Patreon 支持維護](https://www.patreon.com/17395251/join)。

安裝包 SHA-256 `71dcbfc0635404360fd27469095f8f68f5ccf8ad24eaa51ef2c9e1616d4b1865`

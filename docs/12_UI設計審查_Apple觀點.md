# 12　Scheduler.Ui 設計審查｜Apple 觀點，Windows 施工版

## 1　總評

最影響操作的三件事依序是 **清單先犧牲了辨識排程的欄位**、**切換視窗後失去 API 身分**、**操作結果出現在看不到的位置**。
在小畫面，「訂單同步」只剩「訂…」，開內容後又看不到 5296；按下預覽，即使十筆都已回來，眼前仍沒有時間。
先讓工程師在任何視窗都能確認「哪台、哪筆、結果如何」，再統一按鈕與文字。保留 Fluent、群組樹與高密度表格。

## 2　施工清單

**讀表方式**　2026-12-12，以 `305525b` 實測。A 為目前 125% 的 2048×1104 DIP 工作區，B 為同一縮放下套用 1280×672 DIP 的工作區限制。檔名可點開原圖，完整對照在文末。數值除另註外皆為 DIP。

**估算**　S 為單項最多半個人日，M 為 1～2 人日，L 為 3～5 人日，含局部回歸。P1 必做、P2 建議、P3 可選。優先度依誤操作風險及每日重複成本排序。下表最後一欄的驗收皆應在 A、B 重跑。

|編號|視窗／位置|現況與證據|問題與面向|具體做法|影響範圍|量|優先度|完成條件|
|---|---|---|---|---|---|---|---|---|
|U-1|主清單欄寬|[A01.png](12_UI/A01.png) [B01.png](12_UI/B01.png) 名稱實寬 94→46、群組 84→36、狀態 24→22，描述始終 200。[B18.png](12_UI/B18.png) 只剩一筆仍是「訂…」。|清晰度、容錯。無法靠名稱及停用狀態確認操作對象，逐格懸停才看全。|在 JobsDataGrid 設名稱、群組、狀態、下次時間、上次結果最小寬 152、96、80、168、144。首次配置將這五欄放前面，凍結名稱，描述移到最右，容許水平捲動。已存順序保留，僅修正小於下限的欄寬。|MainWindow、UiSettingsStore、欄位右鍵選單|M|P1|不懸停能讀「訂單同步」「資料交換」、舊版備份的停用狀態與失敗碼 7。拖欄後重開不回縮。|
|U-2|主窗、內容與匯入標題|[A01.png](12_UI/A01.png) 網址只在右上；系統標題是 Quartz Task Scheduler。[A04.png](12_UI/A04.png) [B15.png](12_UI/B15.png) 子窗只見排程或動作。|多 API、容錯。切到另一個同名排程，無法由工作列或子窗確認目標。|共用標題格式，將實際 BaseUrl 的 host:port 放進 Window.Title 與 Fluent TitleBar，例如「5296 · 127.0.0.1 — 訂單同步｜內容」。同一來源套用到匯入、批次、狀態和查詢。保留右上完整 URL，現有刪除確認的標題沿用端點。|全視窗、既有確認框|M|P1|以兩個測試 port 開同名工作，在 Alt+Tab 與遮住主窗的對話框都能辨認，不靠色彩。|
|U-3|工具列換行|[A02.png](12_UI/A02.png) 刪除在執行紀錄旁，[B02.png](12_UI/B02.png) 變成第二排第一顆，紅底比其他動作醒目。|一致性、容錯。縮放或收合群組會改變危險操作位置。|以整組容器取代逐鈕換行。窄版將「複製、執行紀錄、刪除」收入固定的「更多」，刪除置底、上方分隔，保留右鍵與 Delete。現有確認框預設焦點設「否」。|MainWindow 工具列、MainViewModel 確認流程|M|P1|拉動群組分隔線，刪除不單獨換到左端。既有確認按 Enter 不執行刪除，Esc 取消。|
|U-4|多選範圍|[B01.png](12_UI/B01.png) [B02.png](12_UI/B02.png) 從未選到全選，右側均為「顯示 9 / 共 9 筆」，啟用與停用同時可按。|直接回饋、容錯。可見筆數不等於選取數或適用數。|沿用 FilterCountText，選取時改「已選 9 · 顯示 9 / 9」。啟用、停用 ToolTip 從各自命令的目標集合取得適用筆數。|MainViewModel 選取、篩選、刷新|S|P1|全選範例顯示 9，啟用 1、停用 8。縮小篩選後同步更新，刷新不重置。|
|U-5|觸發程序預覽|[A19.png](12_UI/A19.png) 只見頭兩筆；[B19.png](12_UI/B19.png) 按「預覽未來 10 次」後看不到結果，捲到底 [B19b.png](12_UI/B19b.png) 才見十筆。|直接回饋、流暢度。成功看起來和沒有按一樣。|PreviewCommand 執行中停用按鈕，原位改「預覽中…」。完成後在版面更新後對首筆 BringIntoView，固定頁尾，焦點留在按鈕。驗證失敗則定位第一個錯誤欄位。|EditTriggerWindow、EditTriggerViewModel|S|P1|每週一預覽一次即見第一個日期。第二次操作不重複送出，確定與取消不移位。|
|U-6|失敗事件詳情|[B08.png](12_UI/B08.png) [B10.png](12_UI/B10.png) [B17.png](12_UI/B17.png) 首屏顯示事件 203、原因及重複的結束碼，[B20.png](12_UI/B20.png) 捲過空的 StdOut 才見 StdErr 的 Missing input file。|清晰度、容錯。查錯最需要的程式輸出落在下方。|失敗時先列「執行失敗 · 結束碼 7 · 54 毫秒」，接非空 StdErr，再放完整日誌與 StdOut。無內容的輸出區收合，保留全文複製。切換事件時明細捲回頂端。|歷程分頁、ExecutionHistoryWindow、LogViewerWindow 共用明細|M|P1|三入口選同一事件，不捲動就能讀到 Missing input file；一般成功仍先見非空 StdOut。|
|U-7|JSON 預覽|[A15.png](12_UI/A15.png) 九筆全勾、每列都是略過，藍色匯入仍可用。[A16.png](12_UI/A16.png) 實際為成功 0、略過 9。|回饋、流暢度。要等送出後才得到有效異動數。|把既有「共 9 筆」換成「已選 9 · 將匯入 0 · 略過 9」。只在最新預覽已完成且全數確定略過時停用匯入。變更策略時先停用、完成再更新，保留預設略過。|JsonImportViewModel、ImportConfirmButton|M|P1|同一匯出檔重開不必送出；改選或換策略後舊回應不覆蓋新結果。錯誤列仍可查原因。|
|U-8|主畫面連線|[A01.png](12_UI/A01.png) 「已連線」和圓點同為淡綠。XAML 色值 #66BB6A，在 #F5F5F5 參考底色約 2.2:1。|可及性。小字比旁邊的次要資訊更吃力。|圓點保留綠色，狀態文字套 TextFillColorPrimaryBrush。連線中、未連線亦用深字與既有文字區分。|MainWindow 連線樣式|S|P2|以實際背景複測一般字對比至少 4.5:1；灰階可辨三態。|
|U-9|搜尋與表單名稱|[A18.png](12_UI/A18.png) 搜尋框填入後佔位字消失，測得 TextBoxAutomationPeer 名稱為空。[A06.png](12_UI/A06.png) 兩顆按鈕都叫「瀏覽…」。|可及性。焦點移到控制項時缺少用途。|搜尋指定 AutomationProperties.Name「搜尋排程」，欄位以 LabeledBy 指向現有標籤；兩顆按鈕分別命名「瀏覽執行檔」「瀏覽工作目錄」。|MainWindow、AddJobWindow|S|P2|空白及有值時名稱均穩定，Narrator 能逐一區分兩顆瀏覽。|
|U-10|新增、內容／一般|[A03.png](12_UI/A03.png) [A04.png](12_UI/A04.png) 新增與編輯均顯示「儲存設定」，且標籤寫「名稱(M)」「群組(G)」，實作為一般 TextBlock 配 TextBox。|一致性、鍵盤。主動作未說明是建立或更新，括號字母像可用的助憶鍵。|新增用「建立排程」，編輯用「儲存變更」。標籤改 Label.Target 加 AccessText，讓 Alt+M、Alt+G 對到可編輯欄。|AddJobWindow、PrimaryActionText|S|P2|開新增後 Alt+M 到名稱，Tab 到群組；不可編輯欄不取得焦點。|
|U-11|觸發程序清單|[B05.png](12_UI/B05.png) 表中沒有反白列時，「編輯(E)...」「刪除(D)」看起來與新增同樣可用。|直接操作。未選定目標時動作可用性難判斷。|EditTriggerCommand、DeleteTriggerCommand 依 SelectedTrigger 實作 CanExecute，未選灰化。新增、編輯採單一省略號，雙擊照舊。|AddJobWindow 觸發分頁|S|P2|空清單只可新增；選取才可編輯、刪除，移除末筆立即復原。|
|U-12|動作／路徑|[A06.png](12_UI/A06.png) [B06.png](12_UI/B06.png) 執行檔和引數的範例都放在標籤，輸入後仍佔據同等視覺重量，第一、三列同名按鈕。|清晰度。找實際命令時先讀到範例命令。|標籤收為「執行檔」「引數」「開始於（工作目錄）」，範例移到空值 PlaceholderText。兩個瀏覽同寬 80，與欄位相隔 8。|動作分頁、既有範本|S|P3|套用範本後每列僅有一組實值，空白工作目錄行為不變。|
|U-13|設定分頁|[A07.png](12_UI/A07.png) [B07.png](12_UI/B07.png) 重試、補跑、最長時間、並行、輸出一路直排；重試 0 時仍突出 60 秒間隔。|資訊層級。從錯誤回來要找成功碼時需讀完整頁。|用現有文字分成「執行限制」「補跑與重試」「輸出與結果」，區間 16、組內 8。重試 0 時停用間隔但保留值。|AddJobWindow 設定、進階開關|M|P2|進階切換不清值，重試改回 1 能沿用 60；小畫面頁尾保持可用。|
|U-14|歷程分頁頁尾|[A08.png](12_UI/A08.png) 右側已只剩關閉，左側仍有「顯示進階設定」，當頁看不到受它控制的欄位。|一致性。瀏覽記錄時仍能改其他分頁的偏好。|沿用 IsHistoryTabSelected 讓核取方塊 Hidden 且不可 Tab，返回編輯頁還原原值，保留關閉。|AddJobWindow 頁尾|S|P2|歷程 Tab 不停在無關設定；切回設定不改變偏好。|
|U-15|取消與關閉|[B03.png](12_UI/B03.png) [B09.png](12_UI/B09.png) [B14.png](12_UI/B14.png) [B15.png](12_UI/B15.png) 取消皆走 Click，沒有 [B16.png](12_UI/B16.png) 關閉鈕的 IsCancel。|鍵盤、流暢度。相同右下位置缺一致的 Esc 路徑。|將 Esc 接現有取消或關閉命令，優先讓展開的下拉與日期選單消耗。Enter 保留文字換行、清單開啟和名稱查詢，匯入、刪除不設預設。|編輯、觸發、匯入、結果窗|M|P2|打開日期選單按 Esc 只收起，再按才取消；描述按 Enter 換行，不送出。|
|U-16|執行紀錄查詢|[A10.png](12_UI/A10.png) [B10.png](12_UI/B10.png) 並列「查詢」「重新整理」，RefreshAsync 直接呼叫 SearchAsync。|一致性、流暢度。使用者會猜兩者是否採用不同條件。|只保留「查詢」，ToolTip「查詢（Enter／F5）」。F5 和名稱欄 Enter 走同一命令，載入時防重入，沿用既有狀態行。|ExecutionHistoryWindow、ViewModel|S|P2|三種入口各只送一次相同條件，清單翻頁仍可用。|
|U-17|管理記錄|[A11.png](12_UI/A11.png) [B11.png](12_UI/B11.png) 標題「系統管理與稽核紀錄」不同於檢視選單「管理記錄」；類型列反覆顯示「啟用/…」，下方未選時大片留白。|清晰度、一致性。長標題與截掉的類型都增加辨識成本。|標題統一「管理記錄」，類型 MinWidth 112，從操作分類欄優先釋放空間。首次取得資料時選最新列載入詳情，不搶焦點，F5 依事件唯一鍵保留原選取。|SystemLogViewerWindow|M|P2|同秒多筆 106 仍選對原列，未操作即可讀最新記錄。|
|U-18|時間軸|[A12.png](12_UI/A12.png) [B12.png](12_UI/B12.png) 健康檢查一列 48 個點，單點是 8×8 Ellipse，資訊附在圖形 ToolTip。|可及性、直接操作。精準懸停困難，放大每點又會互相覆蓋。|保持 8 的點徑，以 28 高整列找最近 X，最大水平容差 12，相鄰以中點切分。列取得焦點後左右鍵循序讀時間，Enter 沿用雙擊開內容，提供含群組、名稱、時間的自動化名稱。|TimelineRowCanvas、TimelineWindow|L|P2|首尾與密集點均可定位；純鍵盤可讀第 1、48 次並開對排程。|
|U-19|系統狀態|[A13.png](12_UI/A13.png) 底部註冊鈕只露上緣；[B13.png](12_UI/B13.png) 看不到按鈕。捲到底 [B13b.png](12_UI/B13b.png)「立即備份」「註冊自動啟動」同時是藍色。|清晰度、容錯。檢視狀態時兩種改變環境的動作同等突出。|兩者改次要樣式，放在各區標題右側，與同區另一顆相距 8，狹窄時整組換行。保留垂直捲動與既有啟用條件。|SystemStatusWindow|M|P2|任何可見的區標題都能對到同區動作；不以 Enter 啟動備份或註冊。|
|U-20|Windows 匯入|[A14.png](12_UI/A14.png) [B14.png](12_UI/B14.png) 單筆 XML 已轉換，上方來源與下方預覽仍各留大片空間，「轉換預覽」為藍色，「匯入」反而較淡。|直接回饋。完成第一步後視線仍被帶回第一步。|有效預覽後轉換改次要，匯入改主要；來源區收至表頭加最多三列，保留可拖分隔線。換來源即清除舊預覽的有效狀態。|WindowsImportWindow、轉換狀態|M|P2|Demo.xml 轉換後可直接核對名稱、觸發及匯入後停用；換檔不能沿用上次結果。|
|U-21|批次結果|[A16.png](12_UI/A16.png) [B16.png](12_UI/B16.png) 摘要已列略過 9 筆，下面每行仍重複「略過（排程已存在，依『略過已存在』策略略過。）」；長名稱跨行。|清晰度。重複原因讓例外難找。|相同原因分組一次，明細保留群組／名稱，失敗組排最前、逐筆保留原始原因。列內垂直留白 4，保留可選取文字與 Esc。|JsonImportWindow.CreateResultDialog、BatchResultWindow|M|P2|9 筆同原因只出現一次原因文字，明細數與摘要相符；長名稱完整換行。|
|U-22|時間表達|[A01.png](12_UI/A01.png) 下次時間是 24 小時，旁邊觸發摘要是「上午」，[A08.png](12_UI/A08.png) [A10.png](12_UI/A10.png) 記錄又是「下午」，[A19b.png](12_UI/A19b.png) 預覽為 24 小時。|一致性。跨窗核對同一秒要換算。|表格與預覽一律本地時間 yyyy/MM/dd HH:mm:ss，摘要用 HH:mm；保留系統日期選擇器、底層 DateTime 排序及原始日誌。|TriggerDescriptionHelper 顯示層、各記錄欄位|M|P2|同一事件 14:44:45 在三入口一致，跨日排序正確。|
|U-23|主題與狀態圖示|[A01.png](12_UI/A01.png) [A02.png](12_UI/A02.png) 反白後圖示和字已轉白，仍可分辨成功、失敗；[A11.png](12_UI/A11.png) 與 [A17.png](12_UI/A17.png) 則混用文字符號。App.xaml 及多個建構式強制 Light。|可及性、一致性。主題跟隨尚未打通，文字圖示會受字型影響。|先把記錄等級換成主清單同套 SymbolIcon，保留文字；再集中主題入口，將固定前景及選取色改動態資源，最後才跟隨系統。|App.xaml、各 FluentWindow、DataGrid 樣式|L|P3|淺、深色各選一列成功與失敗，前景可讀，開子窗不切回亮色。|

### 建議施工順序

1. **先確認操作對象**　U-1、U-2、U-4，再處理 U-3。用同名排程、混合啟停及有舊欄寬的設定檔驗收，避免破壞 11 號 B7 的使用者偏好。
2. **再縮短確認結果的路徑**　U-5、U-6、U-7 可分頭驗收。分別以十筆預覽、失敗碼 7、九筆重複匯入作固定案例。
3. **後續按元件併單**　U-8～U-16 整理表單與鍵盤，U-17～U-22 整理各檢視及批次流程。U-23 的深色驗收獨立排期，避免只換背景。

## 3　快速改善

以下為 **合計約 4 小時** 的最小施工切片，估算包含 45 分鐘回歸，不代表完成各母項。全部沿用原位置和控制項。

|順序|工作|估時|當場驗收|
|---|---|---:|---|
|1|U-2 先將實際 host:port 前置到主窗和排程內容的原生標題|35 分|[A01.png](12_UI/A01.png) [A04.png](12_UI/A04.png) 用 Alt+Tab 看得到 5296|
|2|U-5 預覽成功後捲到首筆|35 分|[B19.png](12_UI/B19.png) 不需再手動捲到 [B19b.png](12_UI/B19b.png)|
|3|U-4 在既有筆數欄加已選數|35 分|[B02.png](12_UI/B02.png) 全選後有 9，取消後復原|
|4|U-8 連線文字改用主要前景資源|15 分|[A01.png](12_UI/A01.png) 圓點與文字分工|
|5|U-9 搜尋和兩個瀏覽按鈕補自動化名稱|25 分|[A18.png](12_UI/A18.png) [A06.png](12_UI/A06.png) 逐一讀取名稱|
|6|U-10 區分建立與儲存按鈕文字|20 分|[B03.png](12_UI/B03.png) [B04.png](12_UI/B04.png) 100 寬按鈕文字完整|
|7|U-14 歷程頁隱藏進階開關|15 分|[B08.png](12_UI/B08.png) 保留原頁尾高度|
|8|U-17 只先對齊選單與標題「管理記錄」|15 分|[A11.png](12_UI/A11.png) 標題與檢視入口同名|

## 4　設計規範草案

以下是本產品的施工值，以兩組實測畫面為基準，不要求更換套件或字型。

|項目|共用規則|落點|
|---|---|---|
|層級|沿用 Windows 系統字型，主標 24 SemiBold、區標 16 SemiBold、欄名 14 SemiBold、資料與按鈕 14 Regular、更新時間等次要資訊 12 Regular。群組和名稱標籤不再整排 Bold。|[A01.png](12_UI/A01.png) [A04.png](12_UI/A04.png) [A13.png](12_UI/A13.png)|
|間距|4 為基本單位。標籤到欄位 4，同組控制項 8，段落 16，外框 20。表格列高 34～36，文字垂直置中；多行日誌不固定高度。|[B06.png](12_UI/B06.png) [B07.png](12_UI/B07.png) [A10.png](12_UI/A10.png)|
|按鈕|編輯型頁尾靠右，主要在左、取消在右，間隔 8，寬至少 100／80，高至少 32。每一階段最多一顆藍色；純檢視可無。危險動作不作預設，既有確認預設取消。|[B02.png](12_UI/B02.png) [B09.png](12_UI/B09.png) [B13b.png](12_UI/B13b.png) [B14.png](12_UI/B14.png)|
|圖示|用既有 Fluent SymbolIcon 16，圖文相距 6，圖示不另停 Tab。成功勾、失敗驚嘆號、未執行保留字。小圖可維持原尺寸，命中區一般至少 28×28，時間軸採最近點。|[A02.png](12_UI/A02.png) [B12.png](12_UI/B12.png) [A17.png](12_UI/A17.png)|
|狀態色|淺底文字建議成功 #176B36、失敗 #B42318、次要 #525252；用語意資源包裝。實際底色測一般文字至少 4.5:1、關鍵圖形 3:1。選取列採系統選取前景，另有圖形和字。|[A01.png](12_UI/A01.png) [A02.png](12_UI/A02.png) [B10.png](12_UI/B10.png)|
|對話框|標題包括端點與對象。上方篩選，中間內容可捲，頁尾固定。需要修改才有儲存／取消，純結果只留關閉。Tab 依畫面順序，Esc 先收子選單，關閉後焦點回原列。|[B04.png](12_UI/B04.png) [B08.png](12_UI/B08.png) [B09b.png](12_UI/B09b.png) [B16.png](12_UI/B16.png)|
|動態與刷新|原位更新數字、按鈕及明細，不重播進場；自動刷新維持選取與捲動。若收合來源區要轉場，僅限 100～150 ms，系統關閉動畫時直接切換。|[B02.png](12_UI/B02.png) [A14.png](12_UI/A14.png) [B19.png](12_UI/B19.png)|

## 5　不建議做的事

- **把清單換成大卡片或放大所有列高。** [B01.png](12_UI/B01.png) 同屏剛好可看九筆，先修欄寬才保得住跨列比對。
- **只放圖示、套用 macOS 視窗按鈕或調換確認鍵順序。** [B02.png](12_UI/B02.png) 的執行、結束、停用很接近；[B09.png](12_UI/B09.png) 已有 Windows 慣用的右下操作區。保留標籤、標題列、右鍵和快捷鍵。
- **用不同背景色或磨砂效果代表不同 API。** [A02.png](12_UI/A02.png) 選取色已佔滿資料區，[A04.png](12_UI/A04.png) 又能遮住主窗。端點文字在工作列與灰階下更可靠。
- **刷新時讓整表淡出重排，或為每次成功跳出通知。** [A02.png](12_UI/A02.png) 的多選在刷新後仍在；[B19.png](12_UI/B19.png) 的問題只要讓結果進入視野即可解決。保留原位進度，不加橫幅、提醒或通知。
- **為模仿滑動復原而取消刪除確認。** [B02.png](12_UI/B02.png) 全選包含不同群組，現有刪除沒有可驗證的反向操作。保留既有確認與安全性設計，不提供無法兌現的復原按鈕。

## 附錄　實測紀錄與證據範圍

- 先對照 [11 號規格與驗收](11_UI與操作優化規格與驗收清單.md) §9.2～9.4、[前端手冊](01_前端使用者操作手冊.md) §2～6、11～17，以及 [10 號簡報](10_UI操作手冊_%28Security%20C%29.pptx) 內嵌畫面。先前 m-6 已驗證視窗可放入工作區，本輪另看欄位能否讀、結果是否在首屏。
- 建置方案 0 警告、0 錯誤。API、UI 執行輸出複製到暫存目錄，排除既有 DB、WAL、SHM、備份與日誌。使用輸出的 tables_sqlite.sql 新建 TestApi/quartz.db。以 `Kestrel__Endpoints__Http__Url=http://127.0.0.1:5296` 啟動，核對監聽 PID，UI 副本 appsettings.json 指向相同端點。未寫入正式資料庫，結束時已停止測試 API。
- 三群組各三筆，含每日、每週、每月、間隔、一次、API 啟動。以隱藏命令輸出 OK 或 Missing input file，兩筆成功、一筆結束碼 7、一筆停用。Windows 只轉換示範 XML，未停用或匯入任何真實工作。JSON 使用本次匯出套件，呼叫略過既有的匯入，再以實際回應開啟結果窗。
- **操作方式**　暫存 .NET STA 測試宿主載入建置後的 Scheduler.Ui.dll 與 App 資源，實際 Show 各 WPF 視窗，透過控制項、命令及焦點巡訪操作，偏好檔另存暫存區。採視窗視覺樹直接擷取，不含滑鼠，透明底襯淺灰，未擷取原生外框、陰影與 Mica。灰藍色實心遮罩為帳號、路徑去識別。批次結果的原生標題列不在擷取範圍。
- **顯示條件**　原始 125%（1.25），A 工作區 2048×1104 DIP。B 用專案 WindowPlacementHelper.ApplyWorkArea 傳入 1280×672 DIP，套用 95% 上限，主窗實測 1216×638.4。全程未變更 Windows 縮放，結束仍為 125%，無須還原。B 不是縮圖，也未實機切到 200%，不據此判斷跨螢幕銳利度。
- **有測到的行為**　搜尋「訂單」得 1／9，清除再全選，等待 2.8 秒跨過 2.5 秒刷新後，兩組仍選 9 筆且首筆物件相同。新增頁 WPF 順向焦點為分頁、名稱、群組、描述、隱藏、進階、儲存、取消，再回分頁。各組每週一預覽均回傳 10 筆。兩組均實際捲動觸發、系統狀態與失敗明細。
- **速度與限制**　同一輪從 Show 前至 ContentRendered，主窗 A／B 約 531／386 ms，系統狀態 381／486 ms，批次結果 58／46 ms。每組單次，排除建構時間，亦不代表資料載完。未做逐幀、長清單壓測或真實雙 API 並排；未逐鍵實按 Enter／Esc、跑完整 Narrator 或深色模式。此類結論限畫面、命令與 XAML 檢查，表內驗收為施工後測項。沒有以此次樣本認定刷新閃爍或效能退化。

### 原圖索引

|場景|A　原工作區|B　小工作區|
|---|---|---|
|主清單|[A01.png](12_UI/A01.png)|[B01.png](12_UI/B01.png)|
|全選|[A02.png](12_UI/A02.png)|[B02.png](12_UI/B02.png)|
|新增|[A03.png](12_UI/A03.png)|[B03.png](12_UI/B03.png)|
|內容・一般|[A04.png](12_UI/A04.png)|[B04.png](12_UI/B04.png)|
|觸發程序|[A05.png](12_UI/A05.png)|[B05.png](12_UI/B05.png)|
|動作|[A06.png](12_UI/A06.png)|[B06.png](12_UI/B06.png)|
|設定|[A07.png](12_UI/A07.png)|[B07.png](12_UI/B07.png)|
|歷程記錄|[A08.png](12_UI/A08.png)|[B08.png](12_UI/B08.png)|
|每週設定|[A09.png](12_UI/A09.png)|[B09.png](12_UI/B09.png)|
|每週設定捲動後|[A09b.png](12_UI/A09b.png)|[B09b.png](12_UI/B09b.png)|
|執行紀錄查詢|[A10.png](12_UI/A10.png)|[B10.png](12_UI/B10.png)|
|管理記錄|[A11.png](12_UI/A11.png)|[B11.png](12_UI/B11.png)|
|時間軸|[A12.png](12_UI/A12.png)|[B12.png](12_UI/B12.png)|
|系統狀態|[A13.png](12_UI/A13.png)|[B13.png](12_UI/B13.png)|
|系統狀態捲動後|[A13b.png](12_UI/A13b.png)|[B13b.png](12_UI/B13b.png)|
|Windows XML 轉換|[A14.png](12_UI/A14.png)|[B14.png](12_UI/B14.png)|
|JSON 預覽|[A15.png](12_UI/A15.png)|[B15.png](12_UI/B15.png)|
|批次結果|[A16.png](12_UI/A16.png)|[B16.png](12_UI/B16.png)|
|單筆執行紀錄|[A17.png](12_UI/A17.png)|[B17.png](12_UI/B17.png)|
|搜尋訂單|[A18.png](12_UI/A18.png)|[B18.png](12_UI/B18.png)|
|已取得預覽|[A19.png](12_UI/A19.png)|[B19.png](12_UI/B19.png)|
|預覽捲動後|[A19b.png](12_UI/A19b.png)|[B19b.png](12_UI/B19b.png)|
|失敗輸出捲動後|[A20.png](12_UI/A20.png)|[B20.png](12_UI/B20.png)|

## 6　施工進度（第 5 輪，由實作者更新）

整體狀態：全部完成

**範圍**：U-1～U-17、U-19～U-21。**本輪不做**：U-18（時間軸鍵盤與最近點，L）、U-22（時間格式改 24 小時，會改變與 Windows 工作排程器一致的觸發描述，待擁有者決定）、U-23（深色主題，P3／L）。

**規則**：每次執行只做「狀態不是完成」的第一個批次；批次內逐項完成，每項一個 commit（訊息含編號，例如 `fix(U-1): ...`），完成後把該列狀態改為「完成 `<commit>`」並在「測試」欄填測試方法名稱（以 `u1_`、`u2_`… 開頭）。整批完成後跑一次完整 `dotnet test`，結果寫在該批最後一列的備註。全部批次完成後，把上方「整體狀態」改為 `全部完成`。遇到必須由擁有者決定的事，把「整體狀態」改為 `需要擁有者：<一句話原因>` 並停止。

|批次|編號|狀態|測試|備註|
|---|---|---|---|---|
|1|U-1 主清單欄寬|完成 `fbb588b`|`u1_KeyColumnsRemainReadableAndRestoreWidths_OnSta`||
|1|U-2 視窗標題顯示 host:port|完成 `8c7bdf9`|`u2_SameJobShowsEndpointInBothTitles_OnSta`||
|1|U-4 選取數|完成 `0858a26`|`u4_SelectionAndActionCountsFollowFilterAndRefresh_OnSta`||
|1|U-3 工具列換行與刪除位置|完成 `f3d75e6`|`u3_DeleteStaysGroupedAcrossSplitterChanges_OnSta`、`u3_EnterAndEscapeDeclineDeletion_OnSta`|完整 dotnet test：314 通過、0 失敗、0 略過。|
|2|U-5 觸發預覽捲到首筆|完成 `cedfb3b`|`u5_MondayPreviewShowsFirstDateOnce_OnSta`||
|2|U-6 失敗事件詳情順序|完成 `ce19f20`|`u6_FirstOutputAcrossThreeHistoryViews_OnSta`||
|2|U-7 JSON 預覽將匯入筆數|完成 `4161415`|`u7_OnlyLatestJsonPreviewCountsSelectedRows_OnSta`|完整 dotnet test：320 通過、0 失敗、0 略過。隔離耐久測試（50 排程 × 每 10 秒 × 10 分鐘）：第 2～10 分鐘私有記憶體 83.1 → 83.5 MB（+0.4 MB），Handle 749、739、710、696、826，無持續成長，database is locked 0 次，抽查 Trial1 事件 201 共 62 筆。|
|3|U-8 連線文字對比|完成 `a962645`|`u8_ConnectionTextHasReadableContrast_OnSta`||
|3|U-9 自動化名稱|完成 `df56667`|`u9_AutomationNamesSurviveInput_OnSta`||
|3|U-10 建立／儲存按鈕文字與助憶鍵|完成 `8232eb9`|`u10_PrimaryActionAndIdentityAccessKeys_OnSta`||
|3|U-11 觸發程序編輯／刪除可用性|完成 `993ff7a`|`u11_TriggerActionsFollowSelection_OnSta`||
|3|U-12 動作分頁標籤與佔位字|完成 `f14463d`|`u12_ActionExamplesAndTemplateValues_OnSta`|完整 dotnet test：330 通過、0 失敗、0 略過。隔離耐久測試（50 排程 × 每 10 秒 × 10 分鐘）：第 2～10 分鐘私有記憶體 100.8 → 97.6 MB（−3.2 MB），Handle 997、1026、1046、1104、1029，無持續成長，database is locked 0 次，抽查 Trial1 事件 201 共 60 筆。|
|4|U-13 設定分頁分組|完成 `516e106`|`u13_RetryDelayAndAdvancedValuesSurviveToggle_OnSta`||
|4|U-14 歷程頁隱藏進階開關|完成 `fc5bf43`|`u14_HistorySkipsAdvancedToggleAndKeepsPreference_OnSta`||
|4|U-15 Esc 取消一致|完成 `f8e487d`|`u15_EscapeClosesCalendarBeforeDialog_OnSta`||
|4|U-16 執行紀錄查詢合併按鈕|完成 `fa2f024`|`u16_SearchShortcutsShareQueryAndPaging_OnSta`||
|4|U-17 管理記錄標題與選取|完成 `0f56863`|`u17_AuditDetailsFollowUniqueIdAcrossRefresh_OnSta`|完整 dotnet test：340 通過、0 失敗、0 略過。隔離耐久測試（50 排程 × 每 10 秒 × 10 分鐘）：第 2～10 分鐘私有記憶體 81.2 → 85.0 MB（+3.8 MB），Handle 719、705、690、649、810，無持續成長，database is locked 0 次，抽查 Trial1 事件 201 共 62 筆。|
|5|U-19 系統狀態動作按鈕|完成 `786a28a`|`u19_StatusActionsStayWithSectionHeadings_OnSta`||
|5|U-20 Windows 匯入主次按鈕|完成 `720113b`|`u20_XmlPreviewChangesPrimaryActionUntilSourceChanges_OnSta`||
|5|U-21 批次結果分組|完成 `e176107`|`u21_BatchReasonsGroupOnceAndFailuresStayFirst_OnSta`|完整 dotnet test：346 通過、0 失敗、0 略過。隔離耐久測試（50 排程 × 每 10 秒 × 10 分鐘）：第 2～10 分鐘私有記憶體 95.6 → 97.1 MB（+1.5 MB），Handle 996、1001、1056、1083、1035，無持續成長，database is locked 0 次，抽查 Trial1 事件 201 共 61 筆。|
|6|文件：docs/01、docs/09（新增本輪章節）、USER_MANUAL.md 依實際畫面更新；不修改 docs/10 簡報|完成 `f11c022`|`u1_u21_Round5ManualsAndReleaseNotesMatchUi`|完整 dotnet test：347 通過、0 失敗、0 略過。隔離耐久測試（50 排程 × 每 10 秒 × 10 分鐘）：第 2～10 分鐘私有記憶體 81.6 → 90.1 MB（+8.5 MB），Handle 738、704、758、792、784，無持續成長，database is locked 0 次，抽查 Trial1 事件 201 共 62 筆。|

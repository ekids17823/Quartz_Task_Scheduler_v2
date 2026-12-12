# 應用程式圖示資產（N-2、N-4、N-5）

本目錄存放原創設計之 UI 與 API 應用程式圖示，未引用任何需授權之外部素材、圖庫或字型：

- `scheduler-ui.svg` / `scheduler-ui.ico`：藍色時鐘搭配薄荷色弧線，用於 `Scheduler.Ui.exe` 與所有 UI 視窗。
- `scheduler-api.svg` / `scheduler-api.ico`：同款時鐘右下方加上白環與亮藍角標，用於 `Scheduler.Api.exe` 與通知區域圖示。
- `preview.png`：16、24、32、48、256 px 於白色（`#FFFFFF`）與深灰（`#202020`）背景之對照圖。

## 重新產生圖示

於專案根目錄執行以下指令，即可重新產生所有 `.svg`、`.ico`（含 16、20、24、32、40、48、64、256 px，其中 256 px 採 PNG 壓縮）與 `preview.png`：

```powershell
dotnet run --project tools/IconGenerator/IconGenerator.csproj
```

## 執行時的識別色

[共用色表](../../Scheduler.Core/Constants/InstanceColors.cs) 定義藍、綠、紫、紅、橘、青灰，預設為藍。API 執行檔使用固定圖示。通知區域依 DPI 選用 16、20、24、32 px，透過 [ClockIcon](../../Scheduler.Api/Services/ClockIcon.cs) 重畫角標。白環在 16 px 仍將亮藍角標和錶面分隔開來。管理介面從同一份色表取得「排程總覽」色點和工作列覆疊圖示的顏色。

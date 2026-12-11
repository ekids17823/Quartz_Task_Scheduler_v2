# 應用程式圖示資產（F-7）

本目錄存放原創設計之 UI 與 API 應用程式圖示，未引用任何需授權之外部素材、圖庫或字型：

- `scheduler-ui.svg` / `scheduler-ui.ico`：深藍時鐘主圖形搭配右下角鮮綠播放符號，用於 `Scheduler.Ui.exe` 與所有 UI 視窗。
- `scheduler-api.svg` / `scheduler-api.ico`：同系列深藍時鐘主圖形搭配右下角琥珀橘齒輪符號，用於 `Scheduler.Api.exe` 與通知區域圖示。
- `preview.png`：16、32、48、256 px 於白色（`#FFFFFF`）與深灰（`#202020`）背景之對照圖。

## 重新產生圖示

於專案根目錄執行以下指令，即可重新產生所有 `.svg`、`.ico`（含 16、20、24、32、40、48、64、256 px，其中 256 px 採 PNG 壓縮）與 `preview.png`：

```powershell
dotnet run --project tools/IconGenerator/IconGenerator.csproj
```

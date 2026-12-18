# LIXFNET Native Windows 11 (Rust Core + WinUI 3)

Ứng dụng xem phim native cho Windows 11 **không dùng WebView/Electron** (0% WebView2), siêu nhẹ RAM (~60–110MB) và hỗ trợ **tải phim HLS (.m3u8) về máy xem Offline 100%**.

## Kiến trúc
- **`rust-core/` (`lixfnet_core.dll`)**:
  - Gọi trực tiếp PhimAPI + TMDB (check chéo `movie`/`tv` tránh lệch logo).
  - Bộ lọc quảng cáo HLS `.m3u8` (bỏ `#EXT-X-DISCONTINUITY` và segment quảng cáo).
  - Bộ tải Offline đa luồng (**12 kết nối song song** bằng Tokio + Reqwest Native TLS/Schannel), hỗ trợ **Tạm dừng / Tải tiếp (Resume) / Xóa**, tự tải kèm khóa AES-128 & poster về ổ đĩa (`%LocalAppData%\LixfnetWinUI\downloads`).
  - Máy chủ HTTP cục bộ siêu nhẹ trên `127.0.0.1` phục vụ luồng online đã lọc quảng cáo và phát phim Offline 100% không cần mạng.
  - Kho lưu trữ cục bộ atomic JSON (`store.json`) lưu danh sách phim đã tải & tiến trình xem dở.
- **`winui-app/` (`LixfnetWinUI.exe`)**:
  - Giao diện **WinUI 3 chính chủ Windows 11** (`Microsoft.WindowsAppSDK`, chế độ Unpackaged Self-Contained).
  - Trình phát **MediaPlayerElement** tăng tốc phần cứng GPU (Media Foundation + `AdaptiveMediaSource`), kèm HUD điều khiển kiểu Netflix (Play/Pause, tua mượt, ±10s, tốc độ 0.75x–2x, Toàn màn hình).
  - Ảnh thẻ phim được giải mã đúng kích thước (`DecodePixelWidth`) để giữ RAM cực thấp và cuộn mượt 60fps.

## Cách build và chạy nhanh
```powershell
.\build-and-run.ps1
```

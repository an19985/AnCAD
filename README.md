# AnCAD v1.3.4 — Phần mềm CAD 2D & Chuyển tọa độ VN2000

Kho mã nguồn & phát hành tự động cập nhật của **AnCAD** (`https://github.com/an19985/AnCAD`).

## 1. Hai phiên bản phát hành riêng biệt

1. **Bản AI & MCP (`AnCad_AI_MCP.exe` + `AnCadMcp.exe`)**
   - Đầy đủ tính năng CAD 2D / trắc địa VN2000 + tab **`AI & MCP`**, thanh chat AI trực tiếp (Gemini, Claude, ChatGPT với 5 mức suy luận) và cầu nối MCP cục bộ (`127.0.0.1:48912`).
   - Kết nối trực tiếp **Claude Desktop**, **Codex (ChatGPT)**, **Antigravity (Gemini)**.

2. **Bản Tiêu chuẩn — Không MCP (`AnCad_Standard.exe`)**
   - Biên dịch riêng với `-p:EnableMcp=false`: **loại bỏ hoàn toàn** mã nguồn, cầu nối, cổng mạng và giao diện AI/MCP.
   - Giữ nguyên 100% tính năng CAD 2D, đọc/lưu DWG & DXF mọi phiên bản (R12 → 2018/2024, tự khôi phục lỗi trùng `*Paper_Space`), chuyển tọa độ VN2000 63 tỉnh, KML/KMZ/GPX, Excel, SHX/TCVN3/VNI, OSNAP đầy đủ, bản quyền.
   - Khi cập nhật từ GitHub hoặc Google Drive, bộ cập nhật tự động tải đúng bản `AnCad_Standard.exe` và **lọc bỏ hoàn toàn mọi tệp MCP**.

3. **Công cụ quản lý bản quyền (`AnCadKeyGen.exe`)**
   - Tạo và gia hạn khóa bản quyền (Vĩnh viễn / Có thời hạn / Cộng dồn ngày hết hạn) theo Mã máy (`ANCAD-XXXX-XXXX-XXXX`).

## 2. Tự động cập nhật qua GitHub Releases

- Khi khởi động, AnCAD tự động kiểm tra bản phát hành mới nhất tại `https://github.com/an19985/AnCAD/releases/latest` (và hỗ trợ dự phòng Google Drive).
- Khi có phiên bản mới, phần mềm tự động thông báo và tải về, thay thế tệp thực thi đang chạy rồi tự khởi động lại.
- Để phát hành bản cập nhật mới từ GitHub Actions (`.github/workflows/release.yml`), chỉ cần tạo và đẩy tag mới:
  ```bash
  git tag v1.3.5
  git push origin v1.3.5
  ```
  GitHub Actions sẽ tự động biên dịch cả 4 tệp `.exe` và đăng lên GitHub Releases; tất cả máy đang cài AnCAD sẽ tự động nhận bản cập nhật mới.

## 3. Biên dịch thủ công từ mã nguồn (.NET 8 SDK)

```bash
# Bản 1: Có AI & MCP
dotnet publish src/AnCad/AnCad.csproj -c Release -r win-x64 -p:EnableMcp=true --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=none -p:DebugSymbols=false -o dist/AnCAD_AI_MCP
dotnet publish src/AnCadMcp/AnCadMcp.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:DebugType=none -p:DebugSymbols=false -o dist/AnCAD_AI_MCP

# Bản 2: Tiêu chuẩn (KHÔNG có MCP)
dotnet publish src/AnCad/AnCad.csproj -c Release -r win-x64 -p:EnableMcp=false --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=none -p:DebugSymbols=false -o dist/AnCAD_Standard_NoMCP

# Phần mềm tạo key bản quyền
dotnet publish src/AnCadKeyGen/AnCadKeyGen.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=none -p:DebugSymbols=false -o dist/keygen-win-x64
```

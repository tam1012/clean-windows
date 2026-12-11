<p align="center">
  <img src="docs/logo.png" width="104" alt="Clean Windows">
</p>

<h1 align="center">Clean Windows</h1>

<p align="center">
  <b>Công cụ dọn ổ đĩa Windows minh bạch, an toàn nhiều lớp — cho người dùng phổ thông, lập trình viên và người dùng công cụ AI.</b><br>
  Mã nguồn mở (MIT) · Không quảng cáo · Không thu thập dữ liệu · Không cần cài đặt.
</p>

<p align="center">
  <a href="https://github.com/tam1012/clean-windows/releases/latest"><b>⬇ Tải bản chạy sẵn cho Windows (64-bit)</b></a>
  &nbsp;·&nbsp;
  <a href="#hàng-rào-an-toàn-3-lớp">Hàng rào an toàn</a>
  &nbsp;·&nbsp;
  <a href="#tự-build-từ-mã-nguồn">Tự build</a>
</p>

---

## Tại sao nên dùng Clean Windows?

Nhiều phần mềm dọn máy trên Windows đóng kín mã nguồn, hay quảng cáo gói trả phí, hoặc xoá quá tay làm mất đăng nhập trình duyệt, bản nháp Office hay làm lỗi Windows Update.

**Clean Windows** được viết theo triết lý ngược lại:
- **Minh bạch từng thư mục:** bấm **Xem trước** để thấy chính xác từng đường dẫn sẽ bị xoá trước khi bấm nút.
- **Mặc định bảo thủ:** chỉ tick sẵn các mục chắc chắn an toàn (cache, file tạm cũ, bộ cài cập nhật bỏ quên). Mục nhạy cảm đặt ở nhóm **Cân nhắc** để bạn tự đọc lưu ý rồi quyết định.
- **Đo kết quả thật:** ghi nhật ký chi tiết mọi lần dọn (`logs\`) và báo dung lượng trống thực tế của ổ đĩa trước/sau khi dọn.
- **Tích hợp sẵn cho máy dev & AI:** dọn cache trình duyệt (Chrome, Edge, Brave, Cốc Cốc, Vivaldi, Thorium…), app Electron (VS Code, Cursor, Antigravity, Claude Desktop, Codex…), extension IDE cũ (`.obsolete`), bản cũ Playwright/CapCut/Squirrel, cache lập trình (npm, pip, uv, NuGet, Cargo, Go, Gradle…), kho model AI (HuggingFace, Ollama, LM Studio) và tự lọc **rác dự án cũ (>30 ngày)** (`node_modules`, `.next`, `target`, `dist`, `.venv`…).

---

## Các tính năng chính (5 tab)

| Tab | Làm được gì |
|---|---|
| **Dọn dẹp** | Quét và chia rõ 3 nhóm: **Nên dọn** (tick sẵn), **Cân nhắc** (không tick sẵn) và **Không nên xoá** (chỉ hiển thị thông tin dung lượng). Tự khoá mục khi ứng dụng đang mở. Tuỳ chọn mở rộng thêm kho luật **Winapp2** (~4.000 luật) và **BleachBit**. |
| **Thư mục lớn** | Phân tích dung lượng cả ổ đĩa (tự dùng **WizTree** nếu đã cài để quét trong vài giây, hoặc bộ quét tích hợp). Xem cây thư mục, 200 file lớn nhất và tab **Rác dự án** tự phân biệt dự án cũ (>30 ngày) với dự án đang làm. Xoá xong cập nhật cây ngay không cần quét lại; luôn chuyển vào Thùng rác kèm cảnh báo ngữ cảnh (`.git`, OneDrive, hồ sơ trình duyệt, sức chứa Thùng rác). |
| **File trùng lặp** | Tìm file giống hệt nhau bằng lọc kích thước → lấy mẫu 3 điểm (đầu/giữa/cuối) → so mã **SHA-256** toàn bộ. Tự bỏ qua kho `.git`, thư mục build, file tải dở và file OneDrive trên mây. Nút **Tự chọn thông minh** giữ bản gốc đã cất gọn trong thư mục con và so lại từng byte trước khi chuyển vào Thùng rác. |
| **Windows sâu** | Dọn kho thành phần **WinSxS** bằng DISM chính thức của Microsoft, thu gọn nhanh chỉ mục tìm kiếm `Windows.edb` (`esentutl /d`, giữ nguyên tìm kiếm Start & Outlook) hoặc làm lại từ đầu, tắt/bật giữ gói cập nhật chia sẻ LAN (Delivery Optimization), bật/tắt ngủ đông (Hibernate), mở Disk Cleanup. |
| **Công cụ & thông tin** | Xem sức khoẻ ổ cứng **SMART** (nhiệt độ, độ hao mòn SSD, lỗi đọc/ghi) và dung lượng trống tất cả các ổ đĩa; cài nhanh BleachBit/WizTree qua `winget`; cập nhật kho luật `Winapp2.ini` từ GitHub; mở thư mục nhật ký. |

---

## Hàng rào an toàn 3 lớp

Dù bất kỳ luật nào (kể cả luật cộng đồng Winapp2) yêu cầu, bộ máy dọn của Clean Windows luôn ép qua 3 lớp chặn cứng trong mã nguồn (`Core/Safety.cs` + `Core/Engine.cs`):

1. **Chặn theo đường dẫn:** tuyệt đối không xoá `Desktop`, `Documents`, `Downloads`, `Pictures`, `Videos`, `Music`, `OneDrive`, `.git`, `.ssh`, `.aws`, `.docker`, Windows Credentials/Vault, bản nháp Office/Notepad++, `Windows\System32`, `WinSxS`, `Installer`, `Package Cache`… (trong `C:\Windows` chỉ cho phép đúng vài thư mục tạm/log an toàn).
2. **Chặn theo tên & cấu trúc file:** bảo vệ `Login Data`, `Cookies`, `History`, `Bookmarks`, `Preferences`, `Local State`, `NTUSER.DAT`, `pagefile.sys`… Tự nhận diện hồ sơ Chromium/WebView2 ở bất kỳ đâu trên máy nhờ kiểm tra `Preferences` / `Local State`.
3. **Bảo vệ dữ liệu đang hoạt động:** trong `%TEMP%` và `Windows\Temp` luôn giữ file dưới **24 giờ** (tính theo mốc mới nhất giữa ngày tạo và ngày sửa, tránh xoá nhầm file vừa giải nén). Không bao giờ đi xuyên junction/symlink; bỏ qua file OneDrive chỉ có trên mây và file đang bị tiến trình khác khoá.

---

## Tải về & sử dụng nhanh

**Yêu cầu:** Windows 10 hoặc Windows 11 (64-bit).

1. Vào trang [**Releases**](https://github.com/tam1012/clean-windows/releases/latest) và tải file `CleanWindows-v*-win-x64.zip`.
2. Giải nén vào một thư mục bất kỳ (ví dụ `D:\Tools\CleanWindows`).
3. Mở `CleanWindows.exe` và bấm **Yes** khi Windows hỏi quyền Administrator (cần để dọn `Windows\Temp`, Windows Update, DISM và đọc thông số SMART).
4. *(Tuỳ chọn)* Mở tab **Công cụ & thông tin** → bấm **Cập nhật Winapp2 từ GitHub** để mở rộng kho luật cho hàng nghìn phần mềm, hoặc cài thêm **WizTree** để quét ổ đĩa trong vài giây.

> **Lưu ý về Windows SmartScreen:** Vì đây là dự án mã nguồn mở miễn phí và không mua chứng chỉ ký số trả phí (Code Signing), lần đầu mở có thể Windows hiện thông báo *"Windows protected your PC"*. Bạn có thể bấm **More info → Run anyway**, kiểm tra mã băm `SHA256SUMS.txt` đi kèm bản phát hành, hoặc tự build trực tiếp từ mã nguồn bên dưới. Toàn bộ bản phát hành `.zip` đều được build tự động trực tiếp trên GitHub Actions từ đúng mã nguồn trong repo này.

---

## Tự build từ mã nguồn

Cần [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) trên Windows:

```powershell
git clone https://github.com/tam1012/clean-windows.git
cd clean-windows
dotnet publish src\CleanWindows\CleanWindows.csproj -c Release -r win-x64 --self-contained true -o app
```

### Lệnh tự kiểm tra không cần mở giao diện

Chạy từ thư mục `app\` (mọi lệnh kiểm tra đều **không xoá dữ liệu thật**; `--selftest` chỉ thử trên thư mục tạm riêng rồi tự dọn):

```powershell
.\CleanWindows.exe --selftest kq.txt   # Chạy 59 bài tự kiểm tra hàng rào an toàn & bộ máy dọn
.\CleanWindows.exe --report kq.txt     # Quét ổ hệ thống và xuất báo cáo (chỉ đọc)
.\CleanWindows.exe --tree kq.txt C:\   # Phân tích cây dung lượng & rác dự án
.\CleanWindows.exe --dups kq.txt       # Quét file trùng trong Downloads
.\CleanWindows.exe --health kq.txt     # Kiểm tra dung lượng các ổ & sức khoẻ SMART
```

---

## Ghi nhận & Giấy phép

- **Clean Windows** phát hành theo giấy phép [**MIT**](LICENSE) — bạn được tự do sử dụng, chỉnh sửa và chia sẻ.
- **Winapp2.ini** *(tải riêng từ GitHub khi người dùng bấm cập nhật, không đóng gói kèm mã nguồn)* — © [Winapp2 project](https://github.com/MoscaDotTo/Winapp2), giấy phép **CC BY-SA 4.0**.
- **BleachBit** *(tuỳ chọn cài qua winget, kiểm tra chữ ký số `"Andrew Ziem"` trước khi gọi)* — © Andrew Ziem, **GPL-3**.
- **WizTree** *(tuỳ chọn cài qua winget, kiểm tra chữ ký số `"Antibody Software"` trước khi gọi)* — © Antibody Software, miễn phí cho cá nhân.
- Các tác vụ Windows sâu gọi trực tiếp công cụ có sẵn của hệ điều hành (`DISM`, `esentutl`, `powercfg`, `cleanmgr`, `Delete-DeliveryOptimizationCache`).

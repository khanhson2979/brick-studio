[English](README.md) · **Tiếng Việt**

![Brick Studio. Small screen. Bigger purpose.](docs/images/banner.png)

# Brick Studio

**Small screen. Bigger purpose.**

Màn hình đồng hành cho PC, tùy biến được, chạy trên TrimUI Brick Pro.

Brick sinh ra để chơi game. Tôi muốn nó làm được thêm một chút.

Brick Studio biến chiếc máy chơi game cầm tay thành một màn hình phụ đặt bàn: hiển thị số liệu PC theo thời gian
thực, thông tin hệ thống và hình ảnh tùy chọn, qua một sợi cáp USB.

Làm theo gu riêng, để dùng thật, và vì quyền tự do biến phần cứng thành của mình.

Một dự án của PLAN K.

### Có gì bên trong

* Theo dõi phần cứng PC theo thời gian thực
* Màn hình đồng hành nối qua USB
* Theme và hình nền tùy chọn
* Bố cục hệ thống theo ý mình
* Ứng dụng đi kèm trên Windows

## Hình ảnh

Video ngắn lúc nó đang chạy: [Instagram](https://www.instagram.com/reel/DgkqQvUpPte/).

Trên Brick. Ba màn hình của theme PLAN K, do chính renderer chạy trên máy vẽ ra, với dữ liệu mẫu.

![Ba màn hình PLAN K: hệ thống, tản nhiệt, media](docs/images/screens.png)

Trên PC. Ứng dụng Windows, mở với dữ liệu mẫu.

![Studio: trình sửa theme](docs/images/app-studio.png)

![Templates: PLAN K và các dashboard cổ điển](docs/images/app-templates.png)

![Fans: đường cong nhiệt độ - tốc độ quạt](docs/images/app-fans.png)

## Phần cứng hỗ trợ và tính năng

| | |
|---|---|
| Thiết bị | TrimUI Brick Pro (tg5040, 1024 x 768) chạy [NextUI](https://github.com/LoveRetro/NextUI). Brick đời đầu dùng chung nền tảng và độ phân giải; chưa được kiểm |
| PC | Windows 10 hoặc 11, 64-bit. .NET Framework 4.7.2 trở lên, Windows đã có sẵn |
| Kết nối | Một sợi cáp USB truyền dữ liệu. Không cần mạng, không cần tài khoản |
| Số liệu card đồ họa | Card NVIDIA, đọc qua `nvidia-smi` của chính driver |
| Nhiệt độ CPU, quạt bo mạch chủ | Bo mạch nào LibreHardwareMonitor đọc được. Cần quyền quản trị và driver PawnIO |
| Bơm và nước làm mát | Aquacomputer D5 Next |

Mọi thứ ở đây được làm và kiểm trên một PC để bàn (Windows 10, CPU Intel, card NVIDIA) và một chiếc Brick.
Cấu hình khác chưa được kiểm. Dùng thử thì cho tôi biết kết quả.

**Ổn định.** Tôi dùng hằng ngày.

* Số liệu cập nhật mỗi giây: CPU, card đồ họa, bộ nhớ, ổ đĩa, mạng, thời gian chạy, đồng hồ.
* Theme PLAN K với ba màn hình, và tám dashboard cổ điển, mỗi cái một bảng màu.
* Studio: chọn khối trên từng màn hình, thứ tự và tiêu đề, hình nền hoặc logo cho từng màn, màu nhấn.
* Chuyển màn: L / R trên Brick, tự xoay vòng, hoặc bấm đúp một màn trong Studio. Bảy hiệu ứng chuyển màn.
* Màn hình chờ khi PC im lặng, và đếm ngược khi Windows tắt máy.
* Cài đặt, cập nhật và gỡ bỏ trong một tệp. Khởi động cùng Windows, nằm ở khay hệ thống.

**Thử nghiệm.** Chạy được trên máy tôi. Mỗi tính năng dựa vào một phần cứng, firmware hoặc dịch vụ trực tuyến
cụ thể, và chưa ai khác thử.

* Đường cong quạt cho quạt bo mạch chủ và quạt card đồ họa.
* Đèn LED của Brick: màu, hiệu ứng, độ sáng.
* Khối bơm và nước làm mát (một dòng bơm).
* Lớp GIF và video trong theme.
* Now playing: tên bài và nghệ sĩ từ phiên media của Windows.
* Khối Claude usage.
* Custom block: số liệu của riêng bạn từ bất kỳ địa chỉ nào trả về JSON.
* Ước lượng công suất cả máy.
* Font riêng cho các con số lớn.

![Tám dashboard cổ điển](docs/images/themes.png)

![Bảy hiệu ứng chuyển màn, mỗi cái chụp ở giữa chừng](docs/images/transitions.png)

## Tải về và cài đặt

1. Tải `BrickStudio-Setup-<phiên bản>.zip` và `SHA256SUMS.txt` ở [bản phát hành mới nhất](../../releases/latest).
2. Kiểm tra tệp tải về. Hai giá trị phải trùng nhau.

   ```powershell
   Get-FileHash .\BrickStudio-Setup-1.0.1.zip -Algorithm SHA256
   Get-Content .\SHA256SUMS.txt
   ```

3. Giải nén vào đâu cũng được. Bấm đúp **BrickStudio-Setup.cmd**, chọn **1** (Install / update) và đồng ý hộp
   thoại của Windows.
4. Tùy chọn, để có nhiệt độ CPU, tốc độ quạt bo mạch chủ và đường cong quạt: cài driver PawnIO, rồi bật
   **Settings > Full sensor access**.

   ```powershell
   winget install namazso.PawnIO
   ```

Chương trình chưa được ký số. Windows SmartScreen có thể hỏi trước khi chạy bộ cài; checksum ở trên là để bạn
tự kiểm.

Cập nhật, quay lại bản cũ và gỡ cài đặt nằm trong [INSTALL.md](INSTALL.md). Theme và thiết lập của bạn lưu ở
`%APPDATA%\BrickStudio` và không mất khi cập nhật.

## Thiết lập trên TrimUI

1. Brick phải chạy NextUI. Brick Studio không cài và không đổi firmware.
2. Cắm Brick vào PC bằng cáp USB truyền dữ liệu rồi bật máy.
3. Mở **Brick Studio**. Trang **Device** chỉ ra đúng một bước tiếp theo: *Connect the Brick*, rồi *Install app*,
   rồi *Choose a template*.
4. **Templates > PLAN K > Use on Brick.** Brick hiện màn hình đầu tiên.

Trên Brick: **L / R** chuyển màn, **A** đổi màu, **B** đóng màn hình hiển thị và về lại NextUI.
Ứng dụng hiển thị nằm ở **Tools > BrickStudio** và mở được từ đó. Trong Settings có công tắc để tự mở mỗi khi
cắm Brick.

Chỉ một thư mục trên thẻ SD bị ghi: `/mnt/SDCARD/Tools/tg5040/BrickStudio.pak`. Không đụng firmware, không đụng
tệp hệ thống.

## Tùy biến theme

Bắt đầu ở **Templates**. Chọn PLAN K hoặc một dashboard cổ điển, rồi **Use on Brick** hoặc **Customize**.

Trong **Studio**:

* Bật tắt khối cho từng màn hình, kéo để đổi thứ tự, đổi tiêu đề.
* Thả một tấm hình vào cửa sổ, hoặc dán bằng Ctrl+V, để làm hình nền hay logo. Mỗi màn hình có thể có hình nền
  riêng. Hình không bao giờ bị bóp méo: giữ đúng tỉ lệ, hoặc lấp đầy khung bằng cách cắt.
* Đặt màu nền canvas và màu nhấn, hoặc chọn một trong chín bảng màu.
* Bấm vào vùng canvas trống để chỉnh thiết lập của theme: tự xoay vòng giữa các màn, và hiệu ứng chuyển màn
  (Depth, Slide, Fade, Zoom, Sweep, Panels, Glitch, hoặc mỗi lần một kiểu).
* Khung xem trước chính là renderer thật. Chuyển qua lại giữa dữ liệu mẫu và số liệu trực tiếp của PC này.
* **Apply to Brick** gửi theme qua USB.

Theme là một tệp văn bản thuần. Không có gì trong đó được thực thi.

## Xử lý sự cố

| Bạn thấy gì | Làm gì |
|---|---|
| Trang Device báo chưa kết nối Brick | Dùng cáp truyền dữ liệu, không phải cáp chỉ sạc. Bật Brick và để ở menu NextUI. |
| Brick hiện "Waiting for PC" | Brick Studio chưa chạy trên PC. Mở từ Start menu hoặc biểu tượng ở khay (ba vạch). |
| Nhiệt độ CPU hiện `--` | Cài PawnIO và bật Settings > Full sensor access. Cần bật Start with Windows và dùng bản đã cài. |
| Không có số liệu card đồ họa | Chỉ đọc được card NVIDIA. |
| Trang Fans không liệt kê quạt nào | Hai bước như với nhiệt độ CPU. Tắt các chương trình chỉnh quạt khác; trang này báo khi có cái đang chạy. |
| Device báo ứng dụng trên Brick đã cũ | Bấm **Update app** ở trang Device. Theme của bạn vẫn còn. |
| Pin Brick tụt dù đang cắm | Cổng USB của PC sạc chậm khi màn hình đang bật. Dùng cổng có cấp nguồn, hoặc thỉnh thoảng sạc bằng củ sạc. |
| Chuyện khác | Device > Diagnostics > Copy cho một bản báo cáo để chia sẻ: tên máy, số serial và bài đang phát đã được ẩn. |

## Giới hạn đã biết

* Chỉ chạy trên Windows. Một thiết bị: Brick Pro với NextUI. Firmware gốc không được hỗ trợ. Brick đời đầu chưa được kiểm.
* Mới kiểm trên một PC và một chiếc Brick.
* Chỉ qua USB. Brick phải cắm liên tục.
* Số liệu card đồ họa cần card NVIDIA.
* Nhiệt độ CPU, quạt bo mạch chủ và đường cong quạt cần quyền quản trị và driver PawnIO; Brick Studio không tự
  cài driver này.
* Công suất là ước lượng, không phải đo. Chưa đọc nguồn máy tính hay ổ cắm thông minh.
* Không có giới hạn sạc cho Brick: firmware không cung cấp.
* Cửa sổ ứng dụng chưa hiện số phiên bản. Phiên bản là số trong tên tệp zip bạn đã cài.
* Ứng dụng chỉ có tiếng Anh.

## Thành phần bên thứ ba và lời cảm ơn

Brick Studio không thể có nếu thiếu:

* [LibreHardwareMonitor](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor): cảm biến và điều khiển quạt.
* [PawnIO](https://pawnio.eu): driver mà LibreHardwareMonitor dùng để đọc cảm biến mức thấp.
* Android platform-tools (`adb`): đường truyền USB.
* [NextUI](https://github.com/LoveRetro/NextUI): firmware khiến Brick đủ mở để làm được việc này.
* Space Mono, Orbitron, Stalinist One, Inter, Space Grotesk và IBM Plex Mono, tất cả theo SIL Open Font License,
  cùng bộ icon Lucide.

Giấy phép, nguồn và những gì gói cài mang theo: [THIRD_PARTY_ASSETS.md](THIRD_PARTY_ASSETS.md) (tiếng Anh).
Cách hoạt động, ghi chú an toàn và cách build từ mã nguồn: [docs/TECHNICAL.md](docs/TECHNICAL.md) (tiếng Anh).

## Giấy phép và ghi công

MIT. Xem [LICENSE](LICENSE).

Thiết kế và xây dựng bởi PLAN K. Đây là một dự án cá nhân độc lập, không liên kết với TrimUI, NextUI hay bất kỳ
hãng phần cứng nào.

## PLAN K

### Vì sao tôi làm cái này

Không phải món phần cứng nào cũng phải làm đúng việc nó được sinh ra để làm.

Đôi khi, phần thú vị là tìm xem nó còn có thể trở thành gì khác.

Brick Studio là như vậy.

Thiết kế, xây dựng và chia sẻ bởi PLAN K.

[khanhsson.com](https://khanhsson.com) · [Instagram @plank.byks](https://www.instagram.com/plank.byks/)

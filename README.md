# LopHoc – Phần mềm quản lý phòng máy qua mạng LAN

Phần mềm giúp giáo viên quản lý phòng máy 30–40 máy Windows 10/11 trong giờ học. Gồm hai phần:

| Thành phần | Chạy ở đâu | Việc làm |
|---|---|---|
| **LopHoc.Teacher.exe** (ứng dụng giáo viên) | Máy giáo viên | Xem màn hình cả lớp, ra lệnh, nhận cảnh báo |
| **LopHoc.Agent.exe** (agent học sinh) | Mỗi máy học sinh | Chạy nền ở khay hệ thống, thực hiện lệnh, báo thao tác bất thường |

Agent chạy **công khai**: có biểu tượng khiên ở góc phải thanh tác vụ, nhấp đúp để đọc giới thiệu phần mềm làm gì; học sinh được báo khi giáo viên mở xem lớn màn hình, khi bắt đầu chế độ tập trung, khi ứng dụng bị chặn. Phần mềm không ghi bàn phím, mật khẩu hay nội dung cá nhân.

## Tính năng (bản 0.1)

**Theo dõi**
- Lưới ảnh màn hình mọi máy, cập nhật 1 giây/lần (màn hình không đổi thì không gửi lại, nên không tốn băng thông). Ô có huy hiệu KHÓA / TẬP TRUNG / TRÌNH CHIẾU và tên ứng dụng học sinh đang dùng.
- Nhấp đúp một ô để xem lớn (khoảng 3 khung hình/giây), có nút khóa / nhắn tin ngay trong cửa sổ.

**Trình bày, trình chiếu**
- Chiếu màn hình giáo viên lên mọi máy. Khi đang trình chiếu, màn hình học sinh bị phủ kín và bàn phím bị chặn: học sinh không điều khiển được máy (Ctrl+Alt+Del của Windows thì không chặn được).
- Con trỏ chuột của giáo viên được gửi riêng (gói 9 byte) và học sinh tự vẽ lên, nên rê chuột không làm gửi lại cả khung hình.
- **Chụp ảnh lớp:** nút "📷 Chụp ảnh lớp" lưu ảnh màn hình đầy đủ (1600 px) của các máy đang chọn, hoặc cả lớp, vào `Tài liệu\LopHoc\AnhChup\ngày_giờ\`, mỗi máy một file theo tên máy. Máy chưa trả lời kịp trong 6 giây (hoặc chưa cập nhật phần mềm) được thay bằng ảnh thu nhỏ trong lưới, tên file có "(anh nho)".
- **Gửi file:** nút "📎 Gửi file" gửi một hay nhiều file (mỗi file tối đa 200 MB) tới các máy đang chọn, hoặc cả lớp. File lưu vào thư mục **"Bài giáo viên gửi"** trên màn hình nền của học sinh, được kiểm tra SHA-256 nên không bao giờ hiện file hỏng / dở dang, trùng tên thì thêm "(2)". Kết quả từng máy (đã nhận / lỗi / chưa trả lời) hiện trong bảng cảnh báo. Gửi file không làm chậm lệnh Khóa / Mở khóa.
- **Giơ tay:** học sinh bấm chuột phải vào biểu tượng LopHoc ở khay hệ thống → "Giơ tay hỏi giáo viên"; ô máy của học sinh nhấp nháy, có âm báo và có dòng trong bảng cảnh báo.
- Chiếu màn hình **một học sinh** cho cả lớp xem (chuột phải vào ô → "Chiếu màn hình máy này cho cả lớp").

**Kiểm soát**
- Khóa / mở khóa màn hình (một máy, máy đang chọn, hoặc cả lớp) kèm dòng chữ tùy ý.
- **Chế độ tập trung**: chỉ cho dùng các ứng dụng giáo viên chọn (Word, PowerPoint, Scratch...). Học sinh mở ứng dụng khác sẽ bị thu nhỏ (hoặc đóng hẳn, tùy chọn) và ứng dụng bài học được đưa lên lại. Bộ gõ Unikey / EVKey luôn được phép.
- Chặn ứng dụng luôn có hiệu lực (game, mạng xã hội...): mở lên là bị đóng ngay.
- Gửi tin nhắn. Tắt máy / khởi động lại / đăng xuất từ xa (có hỏi xác nhận, máy học sinh đếm ngược 15 giây).
- Máy vào lớp muộn hoặc khởi động lại để "thoát" sẽ tự nhận lại lệnh khóa / tập trung / chặn đang áp dụng cho cả lớp.

**Cảnh báo thao tác bất thường** (hiện ở bảng dưới, ô máy nhấp nháy đỏ/cam, có âm báo, lưu nhật ký CSV)

| Thao tác | Mức |
|---|---|
| Đóng ứng dụng bài học khi đang tập trung | Nghiêm trọng |
| Cố tắt phần mềm quản lý (sai mật khẩu) | Nghiêm trọng |
| Mở Task Manager / CMD / PowerShell / Regedit khi đang khóa, trình chiếu hoặc tập trung (tự đóng luôn) | Nghiêm trọng |
| Chuyển sang ứng dụng khác khi đang tập trung | Cảnh báo |
| Mở ứng dụng bị chặn | Cảnh báo |
| Mở Task Manager / CMD... lúc bình thường | Cảnh báo |
| Máy mất kết nối (rút mạng, tắt agent) | Cảnh báo |
| Cắm USB | Thông tin |
| Không thao tác quá 5 phút | Thông tin |

Nhật ký cảnh báo: `%LocalAppData%\LopHoc\logs\canh-bao-YYYY-MM-DD.csv` (mở được bằng Excel; chuột phải vào bảng cảnh báo → "Mở thư mục nhật ký").

## Cài đặt

Bộ cài có hai thư mục `GiaoVien` và `HocSinh`.

**1. Chọn mã lớp.** Mã lớp là mật khẩu chung giữa máy giáo viên và máy học sinh (ít nhất 6 ký tự). Máy không có đúng mã lớp sẽ không điều khiển được học sinh. Mã lớp cũng là mật khẩu để tắt agent trên máy học sinh.

**2. Máy giáo viên.** Chép thư mục `GiaoVien` vào máy, nhấp đúp `CaiDat-GiaoVien.bat`, đồng ý quyền Admin, nhập mã lớp. Biểu tượng "LopHoc Giao vien" xuất hiện trên Desktop.

**3. Mỗi máy học sinh.** Cách nhanh nhất: mở `HocSinh\lophoc-agent.json` bằng Notepad, sửa `"ClassKey"` thành mã lớp, lưu lại, rồi chép thư mục `HocSinh` ra USB. Trên từng máy: chép thư mục vào ổ C (không chạy trực tiếp từ ổ mạng), nhấp đúp `CaiDat-HocSinh.bat`, đồng ý quyền Admin. Không cần nhập gì thêm.

Agent sẽ tự chạy mỗi khi có người đăng nhập Windows, và tự bật lại sau tối đa 1 phút nếu bị tắt.

Tùy chọn nâng cao (chạy PowerShell quyền Admin):
```powershell
.\install-agent.ps1 -ClassKey "ma-lop" -Room "P201"            # nhiều phòng chung một mạng: đặt tên phòng
.\install-agent.ps1 -TeacherHost 192.168.1.10                   # mạng chặn broadcast: chỉ định IP máy giáo viên
.\install-agent.ps1 -DisableTaskManager                         # tắt hẳn Task Manager trên máy (cả tài khoản admin)
```
Gỡ: nhấp đúp `GoCaiDat-HocSinh.bat`.

**Mạng:** máy giáo viên mở cổng TCP 47800, máy học sinh nhận UDP 47801 (script đã tự mở tường lửa). Các máy cần cùng một mạng LAN / VLAN để tự tìm thấy nhau; nếu khác mạng, dùng `-TeacherHost`.

## Điều khiển qua internet (Tailscale)

Khi máy giáo viên và các máy học sinh không cùng mạng LAN, dùng [Tailscale](https://tailscale.com) (VPN miễn phí cho dưới 100 thiết bị). Không cần mở cổng router, chạy được cả khi nhà mạng dùng CGNAT. Máy học sinh chủ động kết nối ra máy giáo viên.

**Bước 1. Máy giáo viên.** Chạy `GiaoVien\CaiDat-GiaoVien.bat`. Script cài LopHoc và Tailscale, mở trình duyệt để đăng nhập tài khoản Tailscale, rồi in ra **IP Tailscale** của máy (dạng `100.x.y.z`).

**Bước 2. Tạo auth key** tại https://login.tailscale.com/admin/settings/keys → *Generate auth key*:
- bật **Reusable** (dùng cho cả 40 máy) và **Pre-approved**; chọn hạn ngắn (vài ngày, tối đa 90);
- gắn **tag** `tag:hocsinh` (cần khai báo tag này trong phần Access controls trước);
- vào *Machines* → từng máy → tắt **key expiry** cho máy giáo viên, nếu không máy sẽ bị đăng xuất sau 180 ngày.

**Bước 3. Tạo bộ cài USB** (trên máy có .NET 8 SDK):
```powershell
.\build.ps1 -TeacherHost 100.x.y.z -TailscaleAuthKey tskey-auth-xxxxxxxx
# -ClassKey "ma-lop-dai"   (bỏ trống: tự sinh 20 ký tự và in ra, cần ghi lại để cài máy giáo viên)
```
Thư mục `HocSinh` đã điền sẵn mã lớp, `TeacherHost`, auth key và bộ cài Tailscale. Chép lên USB.

**Bước 4. Mỗi máy học sinh:** chép thư mục `HocSinh` ra ổ C, nhấp đúp `CaiDat-HocSinh.bat`, đồng ý quyền Admin. Script tự cài Tailscale, tự đăng nhập bằng auth key, kiểm tra thấy máy giáo viên rồi mới báo xong. Nếu có lỗi, cửa sổ giữ nguyên để đọc.

**Chặn máy học sinh truy cập lẫn nhau** (nên làm): trong *Access controls* của Tailscale chỉ cho tag học sinh kết nối tới máy giáo viên, cổng 47800:
```json
"tagOwners": { "tag:hocsinh": ["autogroup:admin"] },
"acls": [ { "action": "accept", "src": ["tag:hocsinh"], "dst": ["<IP-hoặc-tên-máy-giáo-viên>:47800"] },
          { "action": "accept", "src": ["autogroup:member"], "dst": ["*:*"] } ]
```

Lưu ý:
- File `tailscale-authkey.txt` và `lophoc-agent.json` trong bộ cài chứa bí mật. Chỉ để trên USB, đừng đưa lên mạng hoặc Git. Auth key chỉ được đọc từ USB, không chép vào máy học sinh; mã lớp thì vẫn nằm trong file cấu hình trên máy học sinh (xem "Giới hạn đã biết").
- Gỡ agent (`GoCaiDat-HocSinh.bat`) không gỡ Tailscale; gỡ riêng trong *Apps* nếu cần.
- Trình chiếu màn hình giáo viên cho cả lớp rất nặng qua internet (xem "Giới hạn đã biết").

## Sử dụng

- **Chọn máy**: bấm vào ô để chọn / bỏ chọn. **Không chọn máy nào = lệnh áp dụng cho cả lớp.**
- Thanh công cụ: Khóa màn hình · Mở khóa · Trình chiếu · Gửi tin nhắn · Chế độ tập trung · Chặn ứng dụng · Nguồn · Cài đặt.
- Chuột phải vào ô máy để có thêm lệnh cho riêng máy đó.
- Khi thoát ứng dụng giáo viên, phần mềm hỏi có mở khóa / tắt trình chiếu cho học sinh không. Nếu máy giáo viên bị tắt đột ngột, máy học sinh tự mở khóa sau 60 giây.

**Tên tiến trình** dùng cho chế độ tập trung và chặn ứng dụng: mở Task Manager → tab Chi tiết (Details), cột Tên, bỏ đuôi `.exe`. Ví dụ Word = `WINWORD`, PowerPoint = `POWERPNT`, Chrome = `chrome`, Zalo = `Zalo`.

## Bảo mật

- Hai bên chứng minh cùng biết mã lớp bằng HMAC-SHA256 trên số ngẫu nhiên (mã lớp không bao giờ gửi qua mạng), rồi mã hóa toàn bộ dữ liệu bằng AES-256-GCM, chống sửa và phát lại gói tin.
- Agent chỉ nghe lệnh từ máy giáo viên chứng minh được mã lớp, nên máy lạ trong mạng không giả làm giáo viên được.

## Giới hạn đã biết (bản 0.1)

- **Chưa được thử trên phòng máy thật.** Mã nguồn đã biên dịch thành công và phần giao thức có kiểm thử tự động, nhưng giao diện và các thao tác Windows cần được thử trên 2–3 máy trước khi dùng cho cả phòng.
- Agent chạy bằng tài khoản học sinh, nên học sinh rất giỏi máy tính có thể đọc được mã lớp trong file cấu hình hoặc dùng Ctrl+Alt+Del → Task Manager để tắt agent. Khi đó giáo viên vẫn nhận cảnh báo "mất kết nối" và agent tự bật lại sau 1 phút. Muốn chặn triệt để cần bản sau chạy agent dạng Windows Service quyền SYSTEM.
- Windows không cho phần mềm nào chặn Ctrl+Alt+Del.
- Qua internet, trình chiếu cho cả lớp cần băng thông upload lớn (hàng chục Mbps); hạ xuống 1 khung/giây trong Cài đặt, hoặc chỉ dùng trình chiếu khi các máy cùng LAN. Xem ảnh thu nhỏ, khóa, nhắn tin, chế độ tập trung vẫn nhẹ.
- Học sinh có quyền trên máy có thể tắt Tailscale ở khay hệ thống; khi đó giáo viên nhận cảnh báo "mất kết nối".
- Trình chiếu gửi ảnh JPEG riêng tới từng máy: mạng 1 Gbps chạy tốt 40 máy ở 4 khung hình/giây; mạng 100 Mbps nên giảm còn 2–3 khung hình/giây trong Cài đặt. Chưa truyền âm thanh.
- Chế độ tập trung với ứng dụng kiểu Store (Máy tính, Cài đặt) chưa nhận diện đúng.
- Chưa chặn trang web (dự kiến bản sau: chặn theo tên miền).

## Cấu trúc mã nguồn

```
src/Common          Giao thức, mã hóa, cấu hình (dùng chung, có test)
src/Shared          Chụp màn hình, hàm Win32
src/StudentAgent    Agent học sinh (WinForms, khay hệ thống)
src/TeacherConsole  Ứng dụng giáo viên (WinForms)
tests/CommonTests   Kiểm thử giao thức (xUnit)
scripts             Script cài đặt / gỡ cài đặt
```

Biên dịch (cần .NET 8 SDK): `build.ps1` trên Windows hoặc `build.sh` trên Linux. Kết quả ở `dist/`, mỗi ứng dụng là một file .exe duy nhất, không cần cài .NET trên máy chạy.

## Nhiều phòng máy

Mỗi phòng nên có **máy giáo viên riêng và mã lớp riêng**: phòng này không thấy và không điều khiển được phòng kia.
Dùng `-Label` để tạo bộ cài riêng cho từng phòng; các phòng không xóa bộ cài của nhau:

```powershell
.\build.ps1 -Label Phong1 -Room P1 -ClassKey <ma-lop-1> -TeacherHost <IP-Tailscale-may-GV-1> -TailscaleAuthKey <key>
.\build.ps1 -Label Phong2 -Room P2                      # mã lớp tự sinh; thêm -TeacherHost khi đã cài máy giáo viên phòng 2
```

Kết quả: `dist\Phong1-GiaoVien.zip`, `dist\Phong1-HocSinh.zip`, `dist\Phong2-GiaoVien.zip`, `dist\Phong2-HocSinh.zip`.
Không có `-TeacherHost` thì bộ cài học sinh chỉ chạy trong mạng LAN (tự tìm máy giáo viên cùng tên phòng, không cài Tailscale).
Muốn điều khiển qua internet: cài máy giáo viên phòng đó trước, lấy IP Tailscale in ở cuối script cài, rồi build lại bộ học sinh với `-TeacherHost`.

## Tự cập nhật

Mỗi lần `build.ps1` chạy, agent và chương trình giáo viên được **đóng dấu số build** (số phút kể từ 2026-01-01) và **ký số** bằng khóa riêng
`keys\update-private.key` (tự tạo lần đầu, **không đưa lên Git, hãy sao lưu**; khóa công khai được nhúng vào chương trình). Kết quả có thêm
`dist\<Label>-CapNhat.zip` chứa `update\agent.exe`, `update\teacher.exe` và hai file manifest.

1. Giải nén gói cập nhật vào thư mục máy giáo viên (cạnh `LopHoc.Teacher.exe`) để có thư mục `update\`.
2. Mở lại chương trình giáo viên: nó tự thay chính nó nếu `update\teacher.exe` mới hơn, và hiện nút **🔄 Cập nhật N máy học sinh** khi có máy cũ hơn.
3. Giáo viên bấm xác nhận: bản mới được gửi (tối đa 6 máy cùng lúc) tới các máy đang rảnh. Máy khóa / trình chiếu / tập trung bỏ qua lần này.
4. Trên máy học sinh, agent chỉ đặt bản mới vào `ProgramData\LopHoc\Update`; tác vụ **LopHoc Updater** (chạy bằng quyền hệ thống mỗi phút, do bộ cài tạo) kiểm tra lại chữ ký,
   thay file và khởi động lại agent. Bản mới không báo "chạy ổn" trong 4 phút thì tự quay về bản cũ (và bản đó bị chặn 24 giờ).

Chỉ nhận bản **mới hơn** có chữ ký hợp lệ, đúng vai trò (agent / giáo viên); bản cũ, bản giả, bản bị sửa đều bị loại. Máy học sinh cài từ bộ cài cũ (chưa có tác vụ cập nhật) phải cài lại một lần.
Lỗi không bắt được được ghi vào `%LOCALAPPDATA%\LopHoc\logs\crash-*.log`; nhật ký cập nhật ở `ProgramData\LopHoc\updater.log`.

## Máy giáo viên không nhận được máy học sinh? (chẩn đoán)

Máy học sinh tìm máy giáo viên theo hai cách, theo thứ tự: (1) nghe **tín hiệu UDP** của máy giáo viên cùng tên phòng trong mạng LAN;
(2) nếu không nghe được thì thử lần lượt các địa chỉ trong `TeacherHost` (một hoặc nhiều, ngăn cách bằng dấu phẩy).
Cách (1) **chỉ hoạt động khi hai máy cùng dải mạng** (ví dụ cùng 192.168.1.x) và mạng không chặn broadcast. Khác dải mạng (192.168.1.x và 192.168.9.x),
Wi-Fi cô lập máy, hoặc VLAN riêng thì phải dùng cách (2): nhập địa chỉ IP máy giáo viên (hiện trên thanh trạng thái chương trình giáo viên).

Khi cài máy học sinh, script tự chẩn đoán và **hỏi địa chỉ IP máy giáo viên** nếu không thấy. Chạy lại bất cứ lúc nào bằng `ChanDoan-HocSinh.bat`
(không cần quyền Administrator): báo cáo mạng, tín hiệu nghe được, thử cổng TCP, nhật ký `ProgramData\LopHoc\State\agent.log`, và kết luận; lưu `lophoc-chan-doan.txt` ra Desktop.

Nguyên nhân hay gặp: (a) máy giáo viên ở **dải mạng khác**; (b) **tường lửa máy giáo viên** chặn cổng 47800 vì hộp thoại "Windows Security – Allow access" bị bỏ qua / bấm Cancel
(Windows tạo quy tác *chặn* thắng quy tắc cho phép): chạy lại `CaiDat-GiaoVien.bat` bằng quyền Administrator, script gỡ quy tắc chặn và mở cổng; (c) cài nhầm bộ cài phòng khác (khác mã lớp, agent.log ghi "SAI MA LOP").

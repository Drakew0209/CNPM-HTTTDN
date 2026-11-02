# Rà soát kiểm thử và bảo vệ mã nguồn — 28/10/2026

## Kết luận

Bộ test ban đầu **chưa đủ** để kết luận hệ thống an toàn hoặc đúng nghiệp vụ trên backend thật. Repo có 34 unit test, 34 Playwright test, 64 request Postman và 21 testcase TestRail. Số lượng request/testcase không phải tỷ lệ coverage mã nguồn; lần rà soát này không đo line/branch coverage.

Các vấn đề về chất lượng test:

- Playwright mặc định chạy MSW trong trình duyệt. Test UI pass không chứng minh truy vấn, transaction, khóa đồng thời và quyền truy cập của ASP.NET/SQL Server đúng.
- Các test mô phỏng desktop cũ gọi cổng 5055, không xác thực cho request cần token, không bắt buộc tạo phiên thành công, và chỉ kiểm tra bảng có một dòng bất kỳ. Vì vậy có thể pass dù thao tác cần kiểm thử không xảy ra. Đã sửa thành mô phỏng dùng chung engine trong tab, kiểm tra status, phiên vừa tạo và chính `data-row-key` của đơn mới. Heartbeat và transport thật nằm trong test backend.
- Nhiều test UI chỉ kiểm tra tiêu đề/bảng xuất hiện. TestRail chủ yếu là mô tả kịch bản; các file kết quả chạy cũ không phải bằng chứng của phiên bản hiện tại.
- Một số assertion Postman chấp nhận nhiều kết quả như `200 hoặc 409`. Cần cố định fixture và kỳ vọng đúng một kết quả cho từng trạng thái; không dùng các assertion này làm bằng chứng hoàn thành giao dịch.

## Kiểm thử được bổ sung

| Tầng | Tệp | Nội dung |
|---|---|---|
| Client API | `unit/api.test.ts` | 40 test về storage hỏng/bị chặn, hình dạng session, header/token, 401/403/404/409/429/5xx, JSON/HTML/204 không hợp lệ, mất mạng, timeout và dọn timer |
| Business simulator | `unit/business-edge.test.ts` | 43 test bổ sung về min/max số tiền, sai kiểu, số lẻ, NaN/Infinity, giỏ hàng rỗng/hỏng, quantity, idempotency, phân trang, mass assignment, snapshot và rollback |
| API thật | `backend/test_security.py` | 18 test với nhiều subcase: 6 vai trò, IDOR, SQL injection, DTO, dữ liệu null, tiền/tồn kho, duyệt đồng thời, mở phiên đồng thời, giá server, hủy đơn, logout và đổi mật khẩu |
| Artifact production | `production/artifacts.test.mjs` | 3 test kiểm tra HTML/bundle và loại source map, TS/C#, mock worker, credential mẫu khỏi phần public |
| HTTP production | `production/test_http.py` | 6 test trên bản publish ASP.NET: deep link SPA, bundle thật, source/config không được phục vụ, API 404/401, không tái tạo account demo |

Đã chạy thành công: **117 unit test**, **18 test backend thật**, **3 test artifact**, **6 test HTTP production**. Playwright: 30 test giao diện đã pass, sau đó 4 test mô phỏng được sửa và chạy lại đều pass. HTTP production được kiểm chứng trên bản publish chạy với `ASPNETCORE_ENVIRONMENT=Production`, không chỉ qua Vite preview.

`backend/run.ps1` tạo database `InternetCafeTests_<GUID>`, nạp schema đã thay toàn bộ tên database, chạy backend ở cổng loopback ngẫu nhiên, rồi dừng đúng process đã tạo và xóa đúng database tạm đó. Script không dùng/reset `InternetCafeDB`. Log và bản publish được giữ trong `dist/InternetCafeTests_<GUID>/`.

## Lỗi đã phát hiện và sửa

1. **Lộ source ở chế độ dev:** các script hiện có chạy Vite dev server; đây là nguyên nhân trình duyệt nhận từng module TS/TSX. Bản production dùng bundle minify, tắt source map, loại mock import và worker, không chứa nút/mật khẩu đăng nhập demo. Backend publish kèm frontend và xử lý deep link.
2. **Logout chưa thu hồi token trên server:** web chỉ xóa storage. Nay gọi `/auth/logout` trước khi dọn phiên cục bộ.
3. **Truy vấn dữ liệu vận hành quá rộng:** Admin/Staff có thể đi qua read model để đọc dữ liệu khách hàng/đơn/tiền/phiên. Đã giới hạn route và chính read model để bảo vệ cả `/workspace`, list lẫn detail; ẩn customer/session ID trên máy của khách khác.
4. **Session hỏng gây lỗi UI:** kiểm tra hình dạng dữ liệu, vai trò và permissions trước khi dùng; phục hồi từ sessionStorage khi localStorage không đọc được.
5. **Phản hồi API không hợp lệ bị coi là thành công:** kiểm tra envelope và xử lý body lỗi `null`, HTML hoặc rỗng.
6. **Đăng ký/đổi mật khẩu và giỏ hàng null:** validation chặn trước khi truy cập `.Length`, `.Count` hoặc hash mật khẩu. Từ chối dòng sản phẩm trùng trong cùng giỏ để tránh kiểm tra tồn kho riêng lẻ.
7. **Replay topup với nội dung khác:** cùng key nhưng khác amount/note nay trả `409 IDEMPOTENCY_CONFLICT`.
8. **Migration lỗi trên DB mới:** SQL Server biên dịch statement dùng `Image_Url`, `Workflow_Status`, `Supplier_ID` trước khi batch thêm cột chạy. Tách bước thêm cột trước khi biên dịch phần migration còn lại.
9. **Hủy đơn bị 500, không hoàn tiền:** index unique chỉ theo Order_ID chặn ghi thêm transaction Refund. Migration đổi thành unique `(Order_ID, Trans_Type)`; vẫn chặn ghi trùng cùng loại, cho phép một charge và một refund.
10. **JSON lỗi bị trả 500:** exception handler giữ status của `BadHttpRequestException`, không gửi exception/stack trace cho client. Route 404 của API chỉ bắt GET để không che mất lỗi Content-Type 415.
11. **Tự cấp tài khoản với mật khẩu mẫu:** ngoài Development, phần seed/account mặc định bị tắt; chỉ bật lại khi cấu hình `Backend:EnableDemoData=true` có chủ đích. Account demo đã tồn tại không tự bị xóa/đổi mật khẩu.

## F12: giới hạn thực tế

Mọi HTML/CSS/JavaScript được gửi xuống trình duyệt đều có thể được đọc, lưu, format lại và sửa cục bộ. Tên endpoint và request/response cũng quan sát được trong Network. Không thể hứa “giấu toàn bộ frontend khỏi F12”. Minify chỉ làm bundle gọn hơn; không phải mã hóa hay cơ chế phân quyền.

`src/api.ts` là client gửi request, không phải source C# của server. Bảo mật nằm ở server: kiểm tra token, vai trò, quyền sở hữu bản ghi, giá tiền/tồn kho và transaction. Không đặt password DB, private API key hay logic cần giữ kín vào frontend hoặc biến `VITE_*`.

Repo GitHub hiện công khai: bất kỳ ai có quyền xem repo vẫn đọc được source, độc lập với cách deploy web. Nếu cần giữ bí mật source ở mức phân phối, chủ repo cần quản lý visibility/quyền truy cập GitHub và chỉ chuyển thư mục publish đến máy phục vụ.

Tham khảo: [OWASP Web Frontend Security](https://cheatsheetseries.owasp.org/cheatsheets/Web_Frontend_Security_Cheat_Sheet.html), [Vite production build](https://vite.dev/guide/build), [Vite env variables](https://vite.dev/guide/env-and-mode).

## Chạy lại

Từ thư mục gốc, PowerShell:

```powershell
Push-Location InternetCafe/apps/admin-web
npm.cmd ci
npm.cmd test
npm.cmd run build
node --test ../../../testing/production/artifacts.test.mjs
# Nếu đã cài Chromium của Playwright, không cần đặt biến này.
$env:PLAYWRIGHT_CHANNEL = 'chrome'
npm.cmd run test:e2e
Pop-Location
powershell.exe -NoProfile -ExecutionPolicy Bypass -File ./testing/backend/run.ps1
```

Cần Node/npm, .NET 10, Python 3, SQL Server LocalDB, sqlcmd; test backend cũng cần frontend đã build để kiểm thử publish.

Đóng gói để deploy:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File ./chay-production.ps1
```

Script build và kiểm tra rồi xuất `dist/production/`. Nó không tự khởi động hoặc triển khai dịch vụ. Chạy DLL từ đúng content root như lệnh script in ra; đặt môi trường Production, connection string qua cấu hình server và dùng HTTPS khi triển khai. Giữ API/SignalR cùng origin hoặc đặt URL phù hợp trước lúc build. Không dùng `npm run dev`, `dev:shared`, `demo` làm server production. `chay-web-admin.bat` và `chay-toan-bo.bat` vẫn là luồng phát triển/demo.

## Giới hạn và việc còn phải kiểm chứng

Danh sách case bổ sung có tiền điều kiện và expected result ở [EDGE_CASES.md](EDGE_CASES.md). Case ghi “cần kiểm chứng” không được tính là đã chạy/pass.

- Chưa chạy lại toàn bộ 64 request Postman, thao tác WPF/ClickOnce trên máy trạm thật, reconnect SignalR nhiều máy hoặc stress test dài hạn.
- Chưa chuyển bearer token sang cookie HttpOnly. Token vẫn được lưu ở storage theo kiến trúc hiện tại; XSS có thể đánh cắp token. Không đưa secret vào bundle và không dựa vào role ở localStorage để phân quyền server.
- NuGet báo dependency `System.Security.Cryptography.Pkcs 9.0.4` có advisory NU1902/NU1903. Cần nâng dependency tương thích và kiểm thử riêng trước khi đưa hệ thống lên môi trường thực tế.
- Dù đã chặn cấp account demo ngoài Development, migration cũ vẫn có các đoạn tạo/sửa dữ liệu mẫu danh mục, món ăn, nhân viên. Cần tách hết seed dữ liệu khỏi schema migration trước khi dùng cho dữ liệu vận hành thật. Account demo đã tạo cần được xử lý/đổi mật khẩu theo quy trình quản trị; bản sửa này không tự thay đổi mật khẩu người dùng.
- Client bundle còn lớn, Vite phát cảnh báo kích thước. Đây là vấn đề hiệu năng cần tối ưu tiếp, không chứng minh có rò rỉ secret.

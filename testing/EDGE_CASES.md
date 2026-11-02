# Các edge case cần duy trì trong kế hoạch kiểm thử

Các case dưới đây mở rộng 21 testcase TestRail hiện có. Dùng DB riêng, fixture xác định và snapshot số dư/tồn kho/sổ cái trước thao tác. Với ca thất bại, kiểm tra cả status/error code và **không có thay đổi dữ liệu từng phần**. Mỗi lỗi state/validation phải có expected result riêng; không chấp nhận chung “200 hoặc lỗi”.

Những trường hợp có bằng chứng tự động hiện tại được ánh xạ trong `COVERAGE_REVIEW.md`. Bảng này là **backlog cần kiểm chứng thêm trên backend/thiết bị thật**, không phải danh sách test đã pass.

| ID | Tiền điều kiện / thao tác | Kỳ vọng cần kiểm chứng |
|---|---|---|
| AUTH-EXT-01 | Token hết hạn đúng thời điểm, gửi 2 request song song | Cả hai bị chặn; UI về login; không hồi sinh token qua sliding expiration |
| AUTH-EXT-02 | Logout ở tab A, tab B còn mở rồi gọi API | Token cũ không truy cập được; không hiện lại dữ liệu nhạy cảm từ cache |
| AUTH-EXT-03 | Quản lý khóa account đang đăng nhập/đang có kết nối hub | Request tiếp theo bị chặn; xác định và kiểm tra chính sách ngắt hub |
| AUTH-EXT-04 | Đổi vai trò account khi token vẫn còn hạn | Server áp dụng vai trò hiện tại, không dùng role cũ từ client/token cache |
| AUTH-EXT-05 | Sai mật khẩu liên tiếp tại Production, vượt giới hạn theo IP | 429 sau ngưỡng; không cấp token; reset đúng cửa sổ; IP khác không bị khóa nhầm |
| AUTH-EXT-06 | Username khác hoa/thường, khoảng trắng đầu/cuối, Unicode | Chuẩn hóa nhất quán khi đăng ký/đăng nhập; không tạo account trùng dưới collation DB |
| AUTH-EXT-07 | Hai request đăng ký cùng username đồng thời | Chính xác một 201 và một 409; không sót customer/account mồ côi |
| AUTH-EXT-08 | Mật khẩu rất dài, JSON lồng sâu, body vượt giới hạn | Từ chối có kiểm soát, không hash payload quá mức, không 500/stack trace |
| SEC-EXT-01 | Sửa role/permissions/ID ở storage của Customer thành Admin | API vẫn 403/404, không trả workspace của Admin |
| SEC-EXT-02 | Dò ID order/session/leave/attendance/payroll của người khác qua mọi action | Không đọc/sửa/duyệt/kết thúc được; không lộ thông tin qua thông báo lỗi |
| SEC-EXT-03 | ID âm, 0, quá lớn, khác prefix, URL encode, segment thừa | 4xx đúng contract, không 500 hoặc truy cập nhầm bản ghi |
| SEC-EXT-04 | Full name/note/feedback chứa HTML, event handler, URL javascript | Không thực thi script khi hiển thị, in hóa đơn hay xem ở vai trò khác |
| SEC-EXT-05 | CSV chứa công thức sau whitespace, newline, Unicode điều khiển | Không thực thi công thức trên các phần mềm spreadsheet được hỗ trợ |
| SEC-EXT-06 | Origin lạ, Origin null, preflight, host giả mạo | Chỉ origin/host đã cấu hình được phép; vẫn cần xác thực API |
| SEC-EXT-07 | Production qua reverse proxy: HTTPS, forwarded headers và rate-limit IP | Không hạ cấp HTTP hoặc gom sai mọi người dùng vào một IP; cấu hình proxy xác định |
| MONEY-EXT-01 | Topup đúng 1.000 và 10.000.000; ngay ngoài biên; số lẻ VND | Contract thống nhất client/mock/SQL về số nguyên hay phần lẻ; không làm tròn mất tiền |
| MONEY-EXT-02 | Hai khách dùng cùng idempotency key | Không replay dữ liệu khách khác; khóa có scope theo danh tính |
| MONEY-EXT-03 | Cùng key, thay thứ tự field JSON và thứ tự dòng món | Định nghĩa fingerprint rõ ràng; payload tương đương không gây thu tiền lần hai |
| MONEY-EXT-04 | Client mất kết nối ngay sau khi server commit, retry | Một nghiệp vụ, một số dư cuối cùng; response retry tham chiếu bản ghi đã commit |
| MONEY-EXT-05 | Hai thu ngân duyệt/reject cùng topup đồng thời | Một quyết định được ghi nhận; bên còn lại 409; không cộng tiền hai lần |
| MONEY-EXT-06 | Hai lần rút tiền đồng thời, tổng yêu cầu vượt số dư | Không âm ví; tổng tiền chi không vượt số dư mở đầu; ledger khớp |
| MONEY-EXT-07 | Order và rút tiền/end-session diễn ra đồng thời | Cùng tính vào tiền giờ đã phát sinh; không tiêu vượt ví; xử lý deadlock/retry rõ ràng |
| MONEY-EXT-08 | Combo bị ngừng/đổi giá sau khi chọn nhưng trước khi xác nhận | Server xác minh combo và mức thưởng hiện tại; một phiếu nạp hợp lệ |
| MONEY-EXT-09 | Giá trị tiền cộng dồn gần giới hạn DECIMAL của DB | Từ chối overflow có kiểm soát, rollback toàn bộ, không 500 làm người dùng retry thu hai lần |
| PC-EXT-01 | Hai khách bắt đầu trên cùng một máy Available | Một phiên thành công; máy chỉ có một active session |
| PC-EXT-02 | Một khách đồng thời bắt đầu trên hai máy khác nhau | Một phiên thành công; không khóa chéo kéo dài; không hai active session |
| PC-EXT-03 | Bắt đầu khi máy Maintenance/InUse/offline | Áp dụng chính sách trạng thái/kết nối thống nhất; không trừ tiền hoặc giữ máy nhầm |
| PC-EXT-04 | Phiên 0 giây, dưới 1 phút, đúng biên làm tròn, qua nửa đêm | Tính tiền theo quy tắc được chốt, không âm, không làm tròn hai lần |
| PC-EXT-05 | Thay hourly rate giữa phiên | Áp dụng giá chốt của phiên, hóa đơn có thể đối soát |
| PC-EXT-06 | Chuyển máy sang máy đang bị người khác mở cùng thời điểm | Transaction nguyên tử; không mất phiên, không chiếm hai máy |
| PC-EXT-07 | Kết thúc phiên cùng lúc SessionMonitor hết số dư | Một Rental transaction; máy được giải phóng một lần; tổng phí không vượt ví |
| PC-EXT-08 | Mất heartbeat tại sát ngưỡng, heartbeat trở lại sau timeout | Đúng grace period; không tự đóng nhầm phiên; khôi phục trạng thái nhất quán |
| PC-EXT-09 | Heartbeat giả mạo ID máy và đọc lệnh shutdown/restart | Cần xác thực danh tính thiết bị; máy lạ không lấy lệnh điều khiển của máy khác |
| FB-EXT-01 | Hai khách cùng mua sản phẩm chỉ còn 1 đơn vị | Một đơn thành công, một OUT_OF_STOCK; không stock âm |
| FB-EXT-02 | Giỏ nhiều món, món cuối không tồn tại/hết hàng/bị ngừng | Không trừ tiền/stock hay tạo order detail từng phần |
| FB-EXT-03 | Dòng sản phẩm trùng ID với biến thể hoa/thường/prefix | Không vượt tồn kho qua chia nhỏ quantity; quy tắc gộp/từ chối nhất quán |
| FB-EXT-04 | Cùng key tạo order đồng thời với payload giống nhau/khác nhau | Một đơn/charge; replay đúng hoặc 409; không 500 do unique index/deadlock |
| FB-EXT-05 | Pending→Served; Served→Cancelled; Customer hủy Preparing | Chặn transition sai với fixture chính xác; không refund/stock sai |
| FB-EXT-06 | Hai người hủy cùng đơn hoặc hủy song song với Preparing/Served | Một trạng thái cuối hợp lệ; tối đa một refund; stock chỉ được trả một lần |
| MRP-EXT-01 | Export đúng tồn, hơn tồn 1, số âm/0/sai kiểu | Đúng biên và rollback; ghi đúng sổ kho |
| MRP-EXT-02 | BOM dùng số lẻ, quantity sản xuất lớn, thiếu một nguyên liệu | Kiểm tra mọi nguyên liệu trước commit; không trừ một phần |
| MRP-EXT-03 | Hai yêu cầu sản xuất cùng dùng phần nguyên liệu cuối | Không âm tồn NVL; tổng thành phẩm khớp tổng nguyên liệu xuất |
| MRP-EXT-04 | Sửa/xóa sản phẩm, supplier hoặc material đang có quan hệ | Có lỗi nghiệp vụ rõ ràng hoặc soft delete; không mất lịch sử hóa đơn/kho |
| HR-EXT-01 | Check-in trước/đúng/sau ca, ca qua nửa đêm, ca không thuộc mình | Áp dụng mốc giờ và quyền sở hữu rõ ràng; không chấm công sai ca |
| HR-EXT-02 | Hai check-in hoặc check-out đồng thời | Một bản ghi/chuyển trạng thái; request lặp không nhân đôi giờ công |
| HR-EXT-03 | Nghỉ phép giao nhau, ngày đầu>ngày cuối, leap day, ca đã làm | Validation và cập nhật lịch nhất quán; không sửa lịch quá khứ đã hoàn tất |
| HR-EXT-04 | Chạy tính lương tháng 2 lần; hai manager chạy đồng thời | Không nhân đôi payroll/bonus/giờ công |
| HR-EXT-05 | Sửa khoản tiền của phiếu Paid, deduction lớn hơn lương, tháng sai | Chặn theo workflow và quy tắc tiền lương đã chốt |
| CRM-EXT-01 | Gửi khảo sát không thuộc target, trước publish/sau close | 403/404 hoặc lỗi lifecycle đúng contract; không tạo response |
| CRM-EXT-02 | Thiếu/thừa câu hỏi, option lạ, gửi hai response đồng thời | Từ chối payload sai; chỉ một response hoàn chỉnh cho một khách |
| REP-EXT-01 | Report nhiều hơn 100 transaction, khoảng không có dữ liệu | Tổng hợp toàn bộ DB, không chỉ một trang; trả số 0 đúng kiểu |
| REP-EXT-02 | From/to sát 00:00, UTC so với UTC+7, ngày cuối năm/leap day | Cùng quy tắc timezone và khoảng đóng/mở giữa UI, API, SQL |
| REP-EXT-03 | Kỳ chỉ refund/withdraw/topup, order chưa Served | Revenue, wallet cashflow và sales được phân biệt theo định nghĩa thống nhất |
| REP-EXT-04 | Đối soát order đã hủy với invoice và ledger | Không còn doanh thu/tiền thu sai; giữ được lịch sử hoàn tiền |
| OPS-EXT-01 | Backend restart giữa giao dịch; SQL timeout/mất kết nối | Transaction rollback hoặc commit trọn vẹn; retry không thu tiền lặp |
| OPS-EXT-02 | SignalR ngắt/reconnect, event trùng hoặc mất/thứ tự đảo | UI lấy lại snapshot chuẩn, không áp dụng số dư hai lần |
| OPS-EXT-03 | Deploy phiên bản mới khi tab cũ và service worker cũ còn mở | Không trộn mock với API thật; xử lý asset cũ và yêu cầu reload an toàn |
| OPS-EXT-04 | Browser storage bị chặn/hết quota, offline→online nhiều tab | Không crash, không mất form không cảnh báo; không tự gửi lại mutation tiền |
| OPS-EXT-05 | Restore backup, chạy migration lần 1/lần 2 trên dữ liệu có sẵn | Schema đủ; không reset/đổi dữ liệu nghiệp vụ hay tạo lại credential mẫu |
| OPS-EXT-06 | Playwright trên Chromium/Firefox/WebKit và màn hình nhỏ | Form dùng được bằng bàn phím, không ẩn thao tác chính hoặc tràn modal |

Ưu tiên cao nhất để tự động hóa tiếp: xác thực thiết bị heartbeat, tranh chấp tồn kho/ví giữa nhiều khách, timeout sau commit, SignalR và timezone thống nhất. Đó là các rủi ro chưa được loại trừ bởi việc ẩn source map hoặc test giao diện pass.

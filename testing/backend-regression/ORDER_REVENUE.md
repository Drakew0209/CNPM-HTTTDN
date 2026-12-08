# Order and revenue regression

Run from the repository root:

```powershell
python testing/backend-regression/order_revenue.py
```

Requires .NET SDK 10, Python 3.9+, sqlcmd and permission to create a temporary database on the configured SQL Server. The script builds the backend, creates a uniquely named InternetCafeRevenueTest database, exercises live APIs, stops its backend process and drops only that temporary database in a finally block. Logs remain under dist/revenue-regression-*.

Checks approved/pending topups, receipts, Pending/Preparing/Served/Cancelled orders, served-only invoices and sales, recognition on the serving date, wallet/stock refunds, and protection against repeated serving/refunding. Existing application databases are not reset or used.

Dashboard operational total includes approved topups plus recognized service sales, per the requested business display. Service revenue in reports remains separate from wallet funding. Legacy served orders without Served_At use Order_Date as a fallback; their historical service time cannot be inferred.

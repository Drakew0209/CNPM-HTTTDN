"""Live API regression on a disposable SQL Server database; never uses InternetCafeDB."""
import json, os, re, socket, subprocess, time, uuid
from datetime import datetime, timezone, timedelta
from pathlib import Path
from urllib.request import Request, urlopen
from urllib.error import HTTPError, URLError

ROOT = Path(__file__).resolve().parents[2]
OUT = ROOT / 'dist' / ('revenue-regression-' + uuid.uuid4().hex[:8])
OUT.mkdir(parents=True, exist_ok=True)
DB = 'InternetCafeRevenueTest_' + uuid.uuid4().hex
connection = json.loads((ROOT / 'InternetCafe/apps/backend/InternetCafe.Backend/appsettings.json').read_text(encoding='utf-8-sig'))['ConnectionStrings']['InternetCafe']
SERVER = os.environ.get('INTERNETCAFE_TEST_SERVER') or next(part.split('=',1)[1] for part in connection.split(';') if part.lower().startswith('server='))
checks = 0
process = None
created = False

def check(condition, message):
    global checks
    if not condition: raise AssertionError(message)
    checks += 1

def sql(statement=None, file=None, database='master'):
    args = ['sqlcmd', '-S', SERVER, '-E', '-C', '-I', '-b', '-d', database]
    args += ['-i', str(file)] if file else ['-Q', statement]
    result = subprocess.run(args, capture_output=True, text=True)
    if result.returncode: raise RuntimeError(result.stdout + result.stderr)
    return result.stdout

def api(path, token=None, body=None, expected=200):
    data = None if body is None else json.dumps(body).encode()
    headers = {'Content-Type': 'application/json'}
    if token: headers['Authorization'] = 'Bearer ' + token
    try:
        with urlopen(Request(base + '/api/v1/' + path, data=data, headers=headers), timeout=15) as response:
            status, payload = response.status, json.load(response)
    except HTTPError as e:
        status, payload = e.code, json.load(e)
    check(status == expected, f'{path}: expected {expected}, got {status}: {payload}')
    return payload.get('data', payload)

def login(username):
    return api('auth/login', body={'username': username, 'password': 'Demo@123'})['accessToken']

def invoices(): return api('invoices', owner)
def workspace(): return api('workspace', owner)
def recognized(): return workspace()['revenueTransactions']
def instant(stamp):
    stamp = re.sub(r'\.(\d+)', lambda match: '.' + match[1][:6].ljust(6, '0'), stamp)
    return datetime.fromisoformat(stamp.replace('Z', '+00:00'))
def chronological(rows, label):
    for row in rows:
        check(row['createdAt'].endswith('Z'), label + ' must serialize UTC')
        check(instant(row['createdAt']) <= datetime.now(timezone.utc)+timedelta(seconds=5), label+' legacy rows must not become future records')
    check(rows == sorted(rows, key=lambda row:(instant(row['createdAt']),int(row['id'].split('-')[-1])),reverse=True), label+' newest timestamp and ID must come first')
def today_total(rows):
    local = timezone(timedelta(hours=7)); today = datetime.now(local).date(); total = 0
    for row in rows:
        stamp = row['createdAt']
        check(stamp.endswith('Z'), 'recognized timestamp must identify UTC')
        stamp = re.sub(r'\.(\d+)', lambda match: '.' + match[1][:6].ljust(6, '0'), stamp)
        if datetime.fromisoformat(stamp.replace('Z', '+00:00')).astimezone(local).date() == today:
            if row['type'] in ('TopUp', 'FoodOrder', 'Rental'): total += row['amount']
            elif row['type'] == 'Refund': total -= row['amount']
    return total

try:
    build = OUT / 'backend'
    subprocess.run(['dotnet', 'build', str(ROOT/'InternetCafe/apps/backend/InternetCafe.Backend/InternetCafe.Backend.csproj'), '-o', str(build)], check=True)
    sql(f"IF DB_ID('{DB}') IS NOT NULL THROW 50000, 'Refusing existing database', 1;")
    schema = (ROOT / 'Database/InternetCafe Final.sql').read_text(encoding='utf-8-sig').replace('InternetCafeDB', DB)
    fixture = OUT / 'fixture.sql'; fixture.write_text(schema, encoding='utf-8-sig')
    created = True
    sql(file=fixture)
    with socket.socket() as sock:
        sock.bind(('127.0.0.1', 0)); port = sock.getsockname()[1]
    base = f'http://127.0.0.1:{port}'
    env = os.environ.copy()
    env['ConnectionStrings__InternetCafe'] = f'Server={SERVER};Database={DB};Integrated Security=true;TrustServerCertificate=true;MultipleActiveResultSets=true'
    env['ASPNETCORE_ENVIRONMENT'] = 'Development'
    log = open(OUT / 'backend.log', 'w', encoding='utf-8')
    process = subprocess.Popen(['dotnet', str(build / 'InternetCafe.Backend.dll'), '--urls', base], cwd=ROOT/'InternetCafe/apps/backend/InternetCafe.Backend', env=env, stdout=log, stderr=subprocess.STDOUT, creationflags=subprocess.CREATE_NO_WINDOW)
    for _ in range(100):
        if process.poll() is not None: raise RuntimeError('Backend exited; inspect backend.log')
        try:
            with urlopen(base+'/health', timeout=1) as response:
                if response.status == 200: break
        except (URLError, OSError): time.sleep(.2)
    else: raise RuntimeError('Backend did not start')
    owner = login('owner')
    initial = workspace()
    chronological(initial['orders'], 'orders')
    chronological(initial['transactions'], 'ledger')
    old_invoices = invoices()
    for invoice in old_invoices:
        stamp = re.sub(r'\.(\d+)', lambda match: '.' + match[1][:6].ljust(6, '0'), invoice['createdAt'])
        check(datetime.fromisoformat(stamp.replace('Z', '+00:00')) <= datetime.now(timezone.utc) + timedelta(seconds=5), 'legacy local timestamps must not become future invoices')
    check(old_invoices == sorted(old_invoices, key=lambda row: (row['createdAt'],row['recordedSequence']),reverse=True), 'API invoices must be in newest recognition order')
    username = 'revenue_' + uuid.uuid4().hex[:12]
    customer = api('customers', owner, {'username': username, 'password':'Demo@123', 'fullName':'Revenue regression', 'phone':'0901234567', 'dateOfBirth':'2000-01-01'})
    gamer = login(username)
    before = today_total(recognized())
    summary_before = api('reports/summary', owner)
    api('reports/analytics', owner)
    funding_key = uuid.uuid4().hex
    funding = api('topups', gamer, {'amount':50000, 'note':'Disposable regression', 'idempotencyKey':funding_key})
    check(funding['createdAt'].endswith('Z'), 'topup creation response must carry UTC')
    check(abs((datetime.now(timezone.utc)-instant(funding['createdAt'])).total_seconds())<10,'topup request must display current local time')
    pending_funding=next(x for x in workspace()['topups'] if x['id']==funding['id'])
    check(pending_funding['createdAt'].endswith('Z') and pending_funding['decidedAt'] is None,'pending request has UTC creation and no decision time')
    funding_id=int(funding['id'].split('-')[-1])
    sql(f"UPDATE dbo.TopUp_Requests SET Requested_At=DATEADD(minute,-5,SYSUTCDATETIME()) WHERE TopUp_ID={funding_id};",database=DB)
    check(today_total(recognized()) == before, 'pending funding must not affect total')
    api(f"topups/{funding['id']}/decision", owner, {'status':'Approved'})
    approved_funding=next(x for x in workspace()['topups'] if x['id']==funding['id'])
    check(approved_funding['decidedAt'].endswith('Z'),'approval timestamp must carry UTC')
    check(abs((datetime.now(timezone.utc)-instant(approved_funding['decidedAt'])).total_seconds())<10,'approval must display current local time')
    check((instant(approved_funding['decidedAt'])-instant(approved_funding['createdAt'])).total_seconds()>=299,'request time must remain distinct from approval time')
    replay=api('topups',gamer,{'amount':50000,'note':'Disposable regression','idempotencyKey':funding_key})
    check(replay['id']==funding['id'] and replay['decidedAt']==approved_funding['decidedAt'],'idempotent replay retains correct UTC decision timestamp')
    check(today_total(recognized()) == before + 50000, 'approved funding must add exactly once')
    check(any(x['customerId']==customer['id'] and x['invoiceType']=='TopUp' and x['totalAmount']==50000 for x in invoices()), 'approved topup receipt must exist')
    check(invoices()[0]['customerId']==customer['id'] and invoices()[0]['invoiceType']=='TopUp','new topup must rank above imported seed invoices')
    api(f"topups/{funding['id']}/decision", owner, {'status':'Approved'}, expected=409)
    check(today_total(recognized()) == before + 50000, 'repeated approval must not add again')
    data=workspace()
    machine=next(x for x in data['computers'] if x['status']=='Available')
    session=api('sessions/start', gamer, {'computerId':machine['id']})
    product=min((x for x in data['products'] if x['stock']>=3 and x['price']>0), key=lambda p:p['price'])
    price=product['price']
    def create_order():
        return api('orders', gamer, {'computerId':machine['id'], 'items':[{'productId':product['id'],'quantity':1}], 'note':'Regression only', 'idempotencyKey':uuid.uuid4().hex})
    def invoice_id(order): return 'invoice-order-' + order['id'].split('-')[-1]
    def not_invoiced(order): check(all(x['id'] != invoice_id(order) for x in invoices()), 'unfinished/cancelled order must not appear as invoice')
    def balance(): return api('me', gamer)['balance']
    def stock(): return next(x for x in workspace()['products'] if x['id']==product['id'])['stock']
    total=before+50000
    # Pending -> Preparing -> Cancelled restores exactly the reserved amount and stock.
    opening_balance=balance(); opening_stock=stock()
    cancelled=create_order(); check(balance()==opening_balance-price, 'order reserves wallet funds')
    data=workspace()
    check(data['orders'][0]['id']==cancelled['id'],'new order must rank above legacy orders')
    check(abs((datetime.now(timezone.utc)-instant(data['orders'][0]['createdAt'])).total_seconds())<10,'new order must display current local time rather than seven hours earlier')
    check(data['transactions'][0]['type']=='FoodOrder' and str(data['transactions'][0]['referenceId'])==str(int(cancelled['id'].split('-')[-1])),'new order debit must rank first in ledger')
    not_invoiced(cancelled); check(today_total(recognized())==total, 'pending not recognized')
    api(f"orders/{cancelled['id']}/transition",owner,{'status':'Preparing'})
    not_invoiced(cancelled); check(today_total(recognized())==total, 'preparing not recognized')
    api(f"orders/{cancelled['id']}/transition",owner,{'status':'Cancelled'})
    check(balance()==opening_balance, 'cancellation refunds full charge')
    chronological(workspace()['transactions'], 'ledger after refund')
    check(workspace()['transactions'][0]['type']=='Refund','latest refund must rank first in ledger')
    check(stock()==opening_stock, 'cancellation restores stock once')
    check(next(x for x in workspace()['orders'] if x['id']==cancelled['id'])['status']=='Cancelled', 'cancelled row retained')
    not_invoiced(cancelled); check(today_total(recognized())==total, 'cancelled charge/refund both excluded from revenue')
    api(f"orders/{cancelled['id']}/transition",owner,{'status':'Cancelled'},expected=409)
    check(balance()==opening_balance and stock()==opening_stock,'retry cannot refund or restore twice')
    # Pending -> Preparing -> Served recognizes on the actual service date, without charging twice.
    served=create_order()
    api(f"orders/{served['id']}/transition",owner,{'status':'Preparing'})
    not_invoiced(served)
    # Put the reservation on yesterday; serving it today must recognize today.
    order_key=int(served['id'].split('-')[-1])
    sql(f"UPDATE dbo.Orders SET Order_Date=DATEADD(day,-1,SYSUTCDATETIME()) WHERE Order_ID={order_key}; UPDATE dbo.Transactions SET Trans_Date=DATEADD(day,-1,SYSUTCDATETIME()) WHERE Order_ID={order_key};",database=DB)
    api(f"orders/{served['id']}/transition",owner,{'status':'Served'})
    check(balance()==opening_balance-price, 'serving must not charge wallet twice')
    check(today_total(recognized())==total+price,'served F&B counted today, not reservation day')
    check(any(x['id']==invoice_id(served) and x['status']=='Paid' for x in invoices()),'served invoice appears')
    check(invoices()[0]['id']==invoice_id(served),'latest served invoice must rank first')
    api(f"orders/{served['id']}/transition",owner,{'status':'Served'},expected=409)
    check(today_total(recognized())==total+price,'repeated serve cannot add revenue twice')
    api(f"orders/{served['id']}/transition",owner,{'status':'Cancelled'},expected=409)
    # Cancelling directly from pending also refunds without creating recognized sales.
    pending=create_order()
    api(f"orders/{pending['id']}/transition",gamer,{'status':'Cancelled'})
    not_invoiced(pending)
    check(balance()==opening_balance-price,'pending cancellation refunds once')
    check(today_total(recognized())==total+price,'pending cancellation leaves revenue unchanged')
    summary_after = api('reports/summary', owner)
    check(summary_after['foodRevenue']==summary_before['foodRevenue']+price, 'report only recognizes served order')
    check(summary_after['netRevenue']==summary_before['netRevenue']+price, 'cancelled orders do not reduce net sales')
    check(summary_after['topups']==summary_before['topups']+50000, 'report separates approved funding')
    day=datetime.now(timezone(timedelta(hours=7))).date().isoformat()
    analytics=api(f'reports/analytics?from={day}&to={day}',owner)
    print(f'PASS: {checks} live API assertions on disposable database: topups, pending/preparing/served/cancelled, invoices, balances, stock and retry protection.')
    (OUT/'result.txt').write_text(f'PASS: {checks} assertions; disposable database only.',encoding='utf-8')
finally:
    if process and process.poll() is None:
        process.terminate()
        try: process.wait(timeout=10)
        except subprocess.TimeoutExpired: process.kill(); process.wait()
    if created:
        assert DB.startswith('InternetCafeRevenueTest_') and len(DB)==56
        sql(f"IF DB_ID('{DB}') IS NOT NULL BEGIN ALTER DATABASE [{DB}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{DB}]; END")

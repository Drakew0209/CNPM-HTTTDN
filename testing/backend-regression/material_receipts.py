"""Live API regression on a disposable SQL Server database; never uses InternetCafeDB."""
import json, os, re, socket, subprocess, time, uuid
from datetime import datetime, timezone, timedelta
from pathlib import Path
from urllib.request import Request, urlopen
from urllib.error import HTTPError, URLError

ROOT = Path(__file__).resolve().parents[2]
OUT = ROOT / 'dist' / ('material-receipts-regression-' + uuid.uuid4().hex[:8])
OUT.mkdir(parents=True, exist_ok=True)
DB = 'InternetCafeMaterialsTest_' + uuid.uuid4().hex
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
    args = ['sqlcmd', '-S', SERVER, '-E', '-C', '-I', '-b', '-l', '5', '-d', database]
    args += ['-i', str(file)] if file else ['-Q', statement]
    result = subprocess.run(args, capture_output=True, text=True, timeout=60)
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

def workspace(): return api('workspace', owner)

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
    mats = initial['materials']; first, second = mats[:2]
    supplier = initial['suppliers'][0]['id']
    lines = [{'materialId': first['id'], 'quantity': 12, 'unitCost': 1000}, {'materialId': second['id'], 'quantity': 2.5, 'unitCost': 2000}]
    def post(body, expected=200, token=owner): return api('material-receipts', token, body, expected)
    def state():
        w = workspace()
        return (w['materials'], w['suppliers'], api('material-receipts', owner))
    before = state()
    for items in [[], [lines[0],lines[0]], [lines[0], {'materialId':'mat-999999','quantity':1,'unitCost':1}], [{**lines[0],'quantity':0}], [{**lines[0],'unitCost':-1}], [{**lines[0],'quantity':0.001}], [{**lines[0],'quantity':'12'}]]:
        post({'newSupplier':{'name':'Must roll back','phone':'0901234567'}, 'items':items},422)
        check(state()==before, 'Rejected receipt must not change supplier, stock or history')
    post({'supplierId':supplier,'newSupplier':{'name':'Both','phone':'0901234567'},'items':lines},422)
    post({'supplierId':'supplier-999999','items':lines},422)
    post({'newSupplier':{'name':'','phone':'bad'},'items':lines},422)
    cashier=login('cashier')
    post({'supplierId':supplier,'items':lines},403,cashier)
    receipt=post({'supplierId':supplier,'note':'Multi-line regression','items':lines})
    rows=api('material-receipts',owner)
    saved=next(r for r in rows if r['id']==receipt['id'])
    check(len(saved['items'])==2,'One receipt must contain two detail rows')
    check(saved['createdAt'].endswith('Z'),'Receipt date must be UTC')
    check(saved['items'][0]['name']==first['name'],'Material name comes from catalog')
    newmats={m['id']:m for m in workspace()['materials']}
    check(newmats[first['id']]['stockQuantity']==first['stockQuantity']+12,'First material stock increment')
    check(newmats[second['id']]['stockQuantity']==second['stockQuantity']+2.5,'Second material fractional stock increment')
    post({'newSupplier':{'name':'Receipt supplier','phone':'0901234567','email':'valid@example.com'},'items':lines})
    check(len(workspace()['suppliers'])==len(initial['suppliers'])+1,'New supplier saved with receipt')
    # Overflow on the second row must roll back the first row and supplier too.
    key=int(second['id'].split('-')[-1])
    sql(f"UPDATE dbo.Materials SET Stock_Quantity=9999999999.99 WHERE Material_ID={key}",database=DB)
    before=state()
    post({'newSupplier':{'name':'Overflow rollback','phone':'0901234567'},'items':lines},422)
    check(state()==before,'Overflow must roll back all receipt changes')
    print(f'PASS: {checks} live API assertions for material receipts, stock and atomic rollback.')
finally:
    if process and process.poll() is None:
        process.terminate()
        try: process.wait(timeout=10)
        except subprocess.TimeoutExpired: process.kill(); process.wait()
    if created:
        assert DB.startswith('InternetCafeMaterialsTest_') and len(DB)==57
        sql(f"IF DB_ID('{DB}') IS NOT NULL BEGIN ALTER DATABASE [{DB}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{DB}]; END")

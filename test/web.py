"""Thử máy chủ web cho iPhone: python test/web.py (tự build bằng csc)."""
import json
import os
import subprocess
import tempfile
import urllib.error
import urllib.parse
import urllib.request

CSC = os.path.expandvars(r'%WINDIR%\\Microsoft.NET\\Framework64\\v4.0.30319\\csc.exe')
work = tempfile.mkdtemp(prefix='lanshare-web-')
exe = os.path.join(work, 'WebHost.exe')
subprocess.run([CSC, '/nologo', '/codepage:65001', '/out:' + exe, '/r:System.Core.dll',
                r'windows\WebShare.cs', r'windows\WebLogo.cs', r'windows\Landing.cs', r'windows\Proto.cs', r'windows\Peers.cs', r'windows\L.cs', r'test\WebHost.cs'], check=True)
failed = 0


def check(name, ok):
    global failed
    failed += not ok
    print('OK ' if ok else 'LOI', name)


def start(port, *extra):
    host = subprocess.Popen([exe, str(port), work, *extra], stdout=subprocess.PIPE, text=True, encoding='utf-8', errors='replace')
    token = host.stdout.readline().split()[1]
    return host, 'http://127.0.0.1:%d/%s/' % (port, token)


def call(url, data=None):
    try:
        with urllib.request.urlopen(urllib.request.Request(url, data=data), timeout=10) as r:
            return r.status, dict(r.headers), r.read()
    except urllib.error.HTTPError as e:
        return e.code, dict(e.headers), e.read()


host, base = start(45497)
try:
    status, headers, body = call(base)
    check('Trang mo duoc, co chinh sach noi dung', status == 200 and b'LanShare' in body and 'Content-Security-Policy' in headers)
    check('Ten may va ghi chu khong chen duoc the HTML', b'<thu>' not in body)
    check('Sai ma bi tu choi', call('http://127.0.0.1:45497/sai/')[0] == 404 and call('http://127.0.0.1:45497/')[0] == 404)
    state = call(base + 'state')[2]
    check('Bao khi co may mo trang', host.stdout.readline().strip() == 'CONNECT 127.0.0.1')
    data = json.loads(state)
    check('Danh sach va ghi chu', data['files'][0]['name'] == 'bao cao.pdf' and data['note'].endswith('<b>x</b>') and b'<' not in state)
    status, headers, body = call(base + 'file/%d/a?view=1' % data['files'][0]['id'])
    check('File khong phai anh luon tai ve', body == b'noi dung pdf' and headers['Content-Disposition'].startswith('attachment'))
    check('Khong tai duoc file ngoai danh sach', call(base + 'file/99/x')[0] == 404 and call(base + 'file/..%2f..%2fx')[0] == 404)
    payload = os.urandom(3_000_000)
    name = urllib.parse.quote('../..\\ảnh 1.jpg', safe='')
    for _ in range(2):
        status = call(base + 'up?batch=b1&count=2&total=6000000&name=' + name, payload)[0]
    inbox = os.path.join(work, 'inbox')
    saved = sorted(os.listdir(inbox))
    check('Gui file, khong thoat khoi thu muc, khong ghi de', status == 200 and saved == ['ảnh 1 (1).jpg', 'ảnh 1.jpg']
          and open(os.path.join(inbox, 'ảnh 1.jpg'), 'rb').read() == payload)
    check('Bao dung dot gui', host.stdout.readline().endswith('2 web-b1\n'))
    check('Gui chu', call(base + 'text', 'xin chao'.encode())[0] == 200)
    check('Phim tat lay chu', call(base + 'note')[2].decode() == 'Chu tu laptop </script><b>x</b>')
    request = urllib.request.Request(base + 'up?name=IMG_1', data=b'jpg', headers={'Content-Type': 'image/jpeg'})
    with urllib.request.urlopen(request, timeout=10) as r:
        check('Phim tat: them duoi file theo kieu', r.status == 200 and os.path.exists(os.path.join(inbox, 'IMG_1.jpg')))
finally:
    host.kill()

host, base = start(45496)
try:
    status, headers, body = call('http://127.0.0.1:46496/')
    check('Trang don sau khi quet QR', status == 200 and b'app.apk' in body and b'intent://pair' in body)
    status, headers, body = call('http://127.0.0.1:46496/app.apk')
    check('Tai duoc APK', status == 200 and body[:2] == b'PK' and 'LanShare.apk' in headers['Content-Disposition'])
    check('Trang don khong phuc vu gi khac', call('http://127.0.0.1:46496/x')[0] == 404)
finally:
    host.kill()

host, base = start(45498, 'no')
try:
    check('Tu choi: hoi truoc', call(base + 'ask?batch=b2&count=1&total=3&name=a', b'')[0] == 403)
    check('Tu choi: khong luu file', call(base + 'up?batch=b2&count=1&name=tu-choi.txt', b'abc')[0] == 403
          and 'tu-choi.txt' not in os.listdir(os.path.join(work, 'inbox')))
finally:
    host.kill()
check('Khong con file do dang', not any(f.endswith('.part') for f in os.listdir(os.path.join(work, 'inbox'))))
raise SystemExit(1 if failed else 0)

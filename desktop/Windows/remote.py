"""StarDuo Windows host for the existing iPhone TLS-PSK and binary-plist protocol."""

import asyncio
import base64
from collections import OrderedDict
import hashlib
import hmac
import ipaddress
import json
import os
from pathlib import Path
import plistlib
import re
import secrets
import socket
import ssl
import struct
import sys
import time
import uuid
import zlib

from ifaddr import get_adapters
from zeroconf import IPVersion, ServiceInfo
from zeroconf.asyncio import AsyncZeroconf

SERVICE = '_starduo-lan._tcp.local.'
LIMIT = 12 << 20


def emit(event, **values):
    print(json.dumps({'event': event, **values}, separators=(',', ':')), flush=True)


def valid_id(value):
    try:
        return isinstance(value, str) and len(value) == 36 and str(uuid.UUID(value)) == value.lower()
    except ValueError:
        return False


def uuid_text():
    return str(uuid.uuid4()).upper()


def persist(path, obj):
    temporary = path.with_name('.' + uuid.uuid4().hex)
    try:
        with temporary.open('x', encoding='utf-8') as target:
            json.dump(obj, target)
            target.flush()
            os.fsync(target.fileno())
        temporary.replace(path)
    finally:
        temporary.unlink(missing_ok=True)


def png(data, w, h):
    if not (0 < w <= 4096 and 0 < h <= 4096 and w*h <= 3*1024*1024 and len(data) == 4*w*h):
        raise ValueError('Invalid companion image dimensions')
    def chunk(kind, body):
        return struct.pack('>I', len(body)) + kind + body + struct.pack('>I', zlib.crc32(kind+body))
    stride = 4*w
    raw = b''.join(b'\0'+data[i:i+stride] for i in range(0, len(data), stride))
    return (b'\x89PNG\r\n\x1a\n' + chunk(b'IHDR', struct.pack('>2I5B', w, h, 8, 6, 0, 0, 0))
            + chunk(b'IDAT', zlib.compress(raw, 2)) + chunk(b'IEND', b''))


def tls_context(code):
    ctx = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
    ctx.minimum_version = ctx.maximum_version = ssl.TLSVersion.TLSv1_2
    ctx.set_ciphers('PSK-AES128-GCM-SHA256')
    key = hashlib.sha256(('StarDuo LAN v1/'+code).encode()).digest()
    ctx.set_psk_server_callback(lambda identity: key if identity == 'StarDuo LAN v1' else b'')
    return ctx


async def receive(reader):
    size, = struct.unpack('>I', await reader.readexactly(4))
    if not 0 < size <= 65536:
        raise ValueError('Invalid phone request length')
    packet = plistlib.loads(await reader.readexactly(size), fmt=plistlib.FMT_BINARY)
    if not isinstance(packet, dict):
        raise ValueError('Invalid phone request')
    return packet


def valid_action(name):
    if not isinstance(name, str) or name.startswith('test.'):
        return False
    if name.startswith(('native_text/', 'config.text/')):
        return len(name) <= 4096
    return bool(re.fullmatch(r'(config\.(choice|number)/[0-9]{1,19}|[a-zA-Z0-9_.+\-]{1,128})', name))


class Host:
    def __init__(self, root):
        root.mkdir(parents=True, exist_ok=True)
        self.settings = root/'windows-pairing.json'
        self.store = json.loads(self.settings.read_text()) if self.settings.is_file() else {'host':uuid_text(), 'phones':{}}
        if not valid_id(self.store['host']) or not isinstance(self.store['phones'], dict):
            raise ValueError('Invalid saved host identity')
        persist(self.settings, self.store)
        self.code = f'{secrets.randbelow(1000000):06}'
        self.name = socket.gethostname()[:48]
        self.servers = {}
        self.client = None
        self.session = ''
        self.snapshot = {}
        self.preview = (0,None)
        self.images = OrderedDict()
        self.image_bytes = 0
        self.pending = set()
        self.route = self.rumble = 0
        self.rumble_seq = 0
        self.last_rumble = 0
        self.addresses = sorted({socket.inet_aton(ip.ip) for a in get_adapters() for ip in a.ips
                                 if isinstance(ip.ip, str) and not ipaddress.ip_address(ip.ip).is_loopback
                                 and not ipaddress.ip_address(ip.ip).is_unspecified})

    async def advertise(self, identity, secret, public):
        if identity in self.servers:
            return
        server = await asyncio.start_server(lambda r,w:self.connection(r,w,secret,public),
                                             '0.0.0.0', 0, ssl=tls_context(secret), ssl_handshake_timeout=5)
        properties = {'id':identity, 'protocol':'1' if public else 'trusted-1'}
        if public:
            properties.update(name=self.name, platform='Windows')
        info = ServiceInfo(SERVICE, identity+'.'+SERVICE, addresses=self.addresses,
                           port=server.sockets[0].getsockname()[1], properties=properties,
                           server='starduo-'+self.store['host'].lower()+'.local.')
        try:
            await self.dns.async_register_service(info)
        except BaseException:
            server.close()
            await server.wait_closed()
            raise
        self.servers[identity] = server,info

    async def open(self):
        if not self.addresses:
            raise RuntimeError('Connect Windows to a local network before sharing.')
        self.dns = AsyncZeroconf(ip_version=IPVersion.V4Only)
        await self.advertise(self.store['host'], self.code, True)
        emit('ready', code=self.code)
        for ticket in self.store['phones'].values():
            await self.advertise(ticket['id'],ticket['key'],False)

    async def close(self):
        if self.client:
            self.client.close()
        for server, info in self.servers.values():
            server.close()
        if hasattr(self,'dns'):
            await self.dns.async_unregister_all_services()
            await self.dns.async_close()

    async def send(self, writer, packet, scoped=True):
        if scoped:
            if writer is not self.client:return
            packet['session'] = self.session
        data = plistlib.dumps(packet, fmt=plistlib.FMT_BINARY, sort_keys=False)
        if len(data)>LIMIT:raise ValueError('Companion frame too large')
        writer.write(struct.pack('>I',len(data))+data)
        await asyncio.wait_for(writer.drain(),3)

    async def connection(self, reader, writer, secret, public):
        try:
            if self.client is not None:return
            nonce=secrets.token_bytes(32)
            await self.send(writer, {'type':'challenge','nonce':nonce}, False)
            response=await asyncio.wait_for(receive(reader),5)
            proof=response.get('proof')
            if (response.get('type')!='proof' or not isinstance(proof,bytes)
                    or not hmac.compare_digest(proof,hmac.digest(secret.encode(),nonce,'sha256')) or self.client):
                return
            self.client=writer
            self.session=uuid_text()
            welcome={'type':'welcome','host':self.name,'hostID':self.store['host'],'protocol':1}
            phone=response.get('remember')
            if public and valid_id(phone):
                ticket=self.store['phones'].get(phone)
                if ticket is None and len(self.store['phones'])<32:
                    ticket={'id':uuid_text(),'key':base64.b64encode(secrets.token_bytes(32)).decode()}
                    self.store['phones'][phone]=ticket
                    persist(self.settings,self.store)
                if ticket is not None:
                    await self.advertise(ticket['id'],ticket['key'],False)
                    welcome['ticket']=ticket
            await self.send(writer,welcome)
            emit('paired',active=True)
            last_action=last_input=0
            while True:
                packet=await asyncio.wait_for(receive(reader),8)
                if packet.get('session')!=self.session:continue
                kind=packet.get('type')
                if kind=='frame':
                    revision=int(self.snapshot.get('present.previewRevision',0))
                    frame={'type':'state','sequence':self.sequence,'snapshot':self.snapshot,'revision':revision}
                    self.sequence+=1
                    if self.preview[0]==revision and self.preview[1] and packet.get('knownFrame')!=revision:
                        frame['png']=self.preview[1]
                    await self.send(writer,frame)
                elif kind=='input':
                    seq=packet.get('sequence',0);axes=packet.get('axes');buttons=packet.get('buttons')
                    if (type(seq) is int and seq>last_input and type(buttons) is int and 0<=buttons<=65535
                        and isinstance(axes,list) and len(axes)==4 and all(type(v) is int and -32767<=v<=32767 for v in axes)):
                        last_input=seq
                        route=packet.get('rumbleRoute',0)
                        self.route=route if type(route) is int and 0<=route<2**32 else 0
                        emit('input',buttons=buttons,axes=axes,route=self.route)
                        if self.rumble and time.monotonic()-self.last_rumble>.20:await self.send_rumble()
                elif kind=='action':
                    seq=packet.get('actionID',0);val=packet.get('value')
                    if type(seq) is int and seq>last_action and type(val) is int and -2**63<=val<2**63 and valid_action(packet.get('name')):
                        last_action=seq
                        emit('action',name=packet['name'],value=val)
                elif kind=='image':
                    key=packet.get('key')
                    if isinstance(key,str) and key.startswith('module:stardew/') and len(key)<=4096:
                        if key in self.images:
                            self.images.move_to_end(key)
                            await self.send(writer,{'type':'image','key':key,'png':self.images[key]})
                        elif key not in self.pending and len(self.pending)<128:
                            self.pending.add(key);emit('image',key=key)
        except (OSError,EOFError,asyncio.IncompleteReadError,ValueError,OverflowError,TimeoutError,plistlib.InvalidFileException):
            pass
        finally:
            if self.client is writer:
                self.client=None;self.session='';self.route=self.rumble=0
                self.pending.clear();self.images.clear();self.image_bytes=0;self.preview=(0,None);self.snapshot={}
                emit('paired',active=False)
            writer.close()

    async def send_rumble(self):
        writer=self.client
        if writer and self.route:
            self.rumble_seq+=1
            try:await self.send(writer,dict(type='rumble',route=self.route,sequence=self.rumble_seq,levels=self.rumble))
            except (OSError,TimeoutError):writer.close()
            self.last_rumble=time.monotonic()

    async def run(self):
        self.sequence=1
        try:
            await self.open()
            while line:=await asyncio.to_thread(sys.stdin.buffer.readline):
                data=json.loads(line)
                if data['kind']=='shutdown':break
                if not self.client:continue
                if data['kind']=='state':
                    self.snapshot={k:v for k,v in data['state'].items() if v is not None}
                    self.snapshot['stardew.host.controller']=bool(data.get('controller'))
                elif data['kind']=='rumble':
                    self.rumble=int(data['levels']);await self.send_rumble()
                elif data['kind']=='image':
                    key=data['key']
                    if key!='__preview' and key not in self.pending:continue
                    writer=self.client
                    encoded=await asyncio.to_thread(png,base64.b64decode(data['rgba']),data['w'],data['h'])
                    if writer is not self.client:continue
                    if key=='__preview':self.preview=(data['revision'],encoded)
                    elif self.client:
                        self.pending.discard(key)
                        if key in self.images:self.image_bytes-=len(self.images.pop(key))
                        self.images[key]=encoded;self.image_bytes+=len(encoded)
                        while self.image_bytes>32<<20:self.image_bytes-=len(self.images.popitem(last=False)[1])
                        writer=self.client
                        try:await self.send(writer,{'type':'image','key':key,'png':encoded})
                        except (OSError,TimeoutError):writer.close()
        finally:
            await self.close()


if __name__=='__main__':
    try:asyncio.run(Host(Path(sys.argv[1])).run())
    except Exception as error:
        emit('error',message=str(error))
        raise SystemExit(1)

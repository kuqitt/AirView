// Exercise our packaged Windows receiver using a disposable identity, on its own ports.
// Only ask for the test instances and never print the private event stream or the PIN.
import assert from 'node:assert/strict'
import {spawn} from 'node:child_process'
import {randomBytes} from 'node:crypto'
import dgram from 'node:dgram'
import {once} from 'node:events'
import {mkdtemp, rm} from 'node:fs/promises'
import net from 'node:net'
import {networkInterfaces, tmpdir} from 'node:os'
import path from 'node:path'
import {createInterface} from 'node:readline'
import {fileURLToPath} from 'node:url'
import pkg from '../package.json' with {type:'json'}

const root = fileURLToPath(new URL('../dist/receiver/', import.meta.url))
const addresses = Object.values(networkInterfaces()).flat().filter(e => e.family === 'IPv4' &&
  !e.internal && /^(10\.|192\.168\.|172\.(1[6-9]|2\d|3[01])\.)/.test(e.address)).map(e => e.address)
const address = process.argv[2] || addresses[0]
assert(address && addresses.includes(address), 'Choose a local LAN IPv4 address: npm run check:airplay -- <IPv4>')
const id = '02:' + randomBytes(5).toString('hex').toUpperCase().match(/../g).join(':')
const name = `悦投自检 ${process.pid}`
const port = 17100
const profile = await mkdtemp(path.join(tmpdir(), 'AirView-test-'))

async function timeout(promise, stage, ms=5000) {
  let timer
  try {
    return await Promise.race([promise, new Promise((_,reject) => {
      timer = setTimeout(() => reject(Error(`${stage} timed out`)), ms)
    })])
  } finally { clearTimeout(timer) }
}

// The embedded responder returns uncompressed PTR, SRV, TXT and A records even
// for a single SRV question. Check the target, not just the presence of a name.
function dnsName(label) {
  const parts = label.split('.').map(s => Buffer.concat([Buffer.from([Buffer.byteLength(s)]),Buffer.from(s)]))
  return Buffer.concat([...parts, Buffer.alloc(1)])
}
async function discovery(label, type) {
  const instance = dnsName(`${label}.${type}`)
  const request = Buffer.concat([Buffer.from('000000000001000000000000','hex'), instance, Buffer.from([0,33,128,1])])
  const socket = dgram.createSocket('udp4')
  socket.bind(0,address)
  await once(socket,'listening')
  try {
    socket.setMulticastInterface(address)
    socket.setMulticastTTL(255)
    socket.setMulticastLoopback(true)
    const response = new Promise((resolve,reject) => {
      socket.on('error',reject)
      socket.on('message',(packet,peer) => {
        if (peer.address === address && peer.port === 5353 && packet.includes(instance)) resolve(packet)
      })
    })
    const send = () => socket.send(request,5353,'224.0.0.251')
    send()
    const retry = setInterval(send,600)
    let bytes
    try { bytes = await timeout(response,`${type} mDNS reply`) } finally { clearInterval(retry) }
    assert(bytes[2]&128)
    let pos=12
    function readLabel() {
      const start=pos
      while (bytes[pos]) pos+=1+bytes[pos]
      return bytes.subarray(start,++pos)
    }
    let target, addr, ptr, txt, srv
    for(let n=bytes.readUInt16BE(6);n>0;n--) {
      const owner=readLabel(), record=bytes.readUInt16BE(pos), size=bytes.readUInt16BE(pos+8)
      pos+=10
      const value=bytes.subarray(pos,pos+size)
      if(record===12 && owner.equals(dnsName(type)))ptr=value.equals(instance)
      if(record===33 && owner.equals(instance)) { srv=value.readUInt16BE(4); target=value.subarray(6) }
      if(record===16 && owner.equals(instance))txt=value.includes('pw=true')
      if(record===1 && owner.equals(target))addr=[...value].join('.')
      pos+=size
    }
    assert(ptr && txt, `Missing ${type} service or pairing flag`)
    assert.equal(srv,port+1)
    assert.equal(addr,address)
    console.log(`${type} PTR, TXT, SRV, A OK`)
  } finally { socket.close() }
}

async function control(run) {
  const client=net.connect({host:address,port:port+1})
  let seq=0
  async function request(method, payload=Buffer.alloc(0), status=200) {
    const reply=new Promise((resolve,reject)=>{
      let data=Buffer.alloc(0)
      function onData(chunk) {
        data=Buffer.concat([data,chunk])
        const end=data.indexOf('\r\n\r\n')
        if(end===-1)return
        const header=data.toString('ascii',0,end)
        const length=Number(header.match(/Content-Length: *(\d+)/i)?.[1]||0)
        if(data.length<end+4+length)return
        client.off('data',onData)
        client.off('error',reject)
        resolve({header,body:data.subarray(end+4)})
      }
      client.on('data',onData).once('error',reject)
    })
    const type=payload.length?'Content-Type: application/x-apple-binary-plist\r\n':''
    client.write(Buffer.concat([Buffer.from(`${method} RTSP/1.0\r\nCSeq: ${++seq}\r\nUser-Agent: AirPlay/550.10\r\n${type}Content-Length: ${payload.length}\r\n\r\n`),payload]))
    const {header,body}=await timeout(reply,method)
    assert(header.startsWith(`RTSP/1.0 ${status} `), `Unexpected status for ${method}`)
    return {header,body}
  }
  try {
    await timeout(once(client,'connect'),'RTSP connect')
    await run(request)
  } finally { client.destroy() }
}

async function startPairing(child, wait) {
  child.stdin.write('pin\n')
  const code=await wait('PIN')
  await control(async request=>{
    assert.match((await request('OPTIONS *')).header,/Public: .*SETUP/i)
    const info=await request('GET /info')
    assert.equal(info.body.toString('ascii',0,8),'bplist00')
    assert(info.body.includes('displays') && info.body.includes('audioFormats'))
    assert(info.body.includes(Buffer.from(name,'utf16le').swap16())||info.body.includes(name))
    console.log('RTSP OPTIONS + /info OK: UTF-8 name, display and audio capabilities')
    await request('POST /pair-pin-start')
    assert(code===await wait('PIN'),'Phone and desktop must display the same code')
  })
  await wait('IDLE')
  child.stdin.write('pin\n')
  assert(code===await wait('PIN'),'Pairing code changed on disconnect')
  return code
}

async function setupPairing(wait, expected) {
  // Binary plist for {method: "pin", user: "02:00:00:00:00:01"} (test device).
  const start=Buffer.from('YnBsaXN0MDDSAQIDBFZtZXRob2RUdXNlclNwaW5fEBEwMjowMDowMDowMDowMDowMQgNFBkdAAAAAAAAAQEAAAAAAAAABQAAAAAAAAAAAAAAAAAAADE=', 'base64')
  await control(async request=>{
    const {body}=await request('POST /pair-setup-pin',start)
    assert(body.subarray(0,8).equals(Buffer.from('bplist00')) && body.includes('salt') && body.includes('pk'))
    const code=await wait('PIN')
    if(expected)assert(code===expected,'Pairing code changed on the second connection')
  })
  await wait('IDLE')
  console.log(expected?'Manual display, pair-pin-start and reconnect share one PIN OK':'Direct pair-setup-pin displays a PIN OK')
}

async function session(mode) {
  const args = ['-pin','-reg','clients.txt','-key','identity.pem','-m',id,'-p',String(port),
    '-s','1920x1080','-fps','60','-nofreeze','-vs','d3d11videosink','-as','wasapisink']
  if(mode==='direct')args.push('-avdec')
  if(mode==='always')args.splice(0,3,'-pw')
  const plugins=path.join(root,'plugins')
  const child=spawn(path.join(root,pkg.productName+'.exe'),args,{cwd:profile,windowsHide:true,env:{
    ...process.env,Path:[root,path.join(process.env.SystemRoot,'System32'),process.env.SystemRoot].join(';'),
    AIRVIEW_NAME:name,AIRVIEW_IPV4:address,AIRVIEW_PAIRED_ONLY:mode==='paired'?'1':'0', GST_REGISTRY_FORK:'no',
    GST_PLUGIN_SYSTEM_PATH_1_0:plugins,GST_PLUGIN_PATH_1_0:plugins,GST_REGISTRY_1_0:path.join(profile,'registry.bin'),
    GST_PLUGIN_SCANNER_1_0:path.join(root,'gst-plugin-scanner.exe'),
  }})
  const closed=once(child,'close').then(([code])=>code)
  child.stderr.resume()
  const lines=createInterface({input:child.stdout})[Symbol.asyncIterator]()
  async function wait(event) {
    const {value,done}=await timeout(lines.next(),event,15000)
    assert(!done,`Receiver exited before ${event} (status ${child.exitCode})`)
    assert(event==='PIN'?/^AIRVIEW PIN \d{4}$/.test(value):value==='AIRVIEW '+event,`Expected ${event}`)
    if(event==='PIN')return value.slice('AIRVIEW PIN '.length)
  }
  try {
    await wait('READY')
    if(mode==='reconnect'){
      await discovery(name,'_airplay._tcp.local')
      await discovery(id.replaceAll(':','')+'@'+name,'_raop._tcp.local')
      await setupPairing(wait,await startPairing(child,wait))
    } else if(mode==='direct') {
      await setupPairing(wait)
    } else if(mode==='always') {
      // Initial SETUP for a dummy device; stop at the AirPlay password prompt.
      const setup=Buffer.from('YnBsaXN0MDDTAQIDBAUGWGRldmljZUlEU2VpdlRla2V5XxARMDI6MDA6MDA6MDA6MDA6MDFPEBAAAAAAAAAAAAAAAAAAAAAATxBIAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAACA8YHCE1SAAAAAAAAAEBAAAAAAAAAAcAAAAAAAAAAAAAAAAAAACT','base64')
      await control(async request=>{
        await request(`SETUP rtsp://${address}/1`,setup,401)
        await wait('PIN')
      })
      await wait('IDLE')
      console.log('Per-connection verification shows a PIN when the phone asks for a password OK')
    } else {
      child.stdin.write('pin\n')
      await control(request=>request('POST /pair-pin-start',undefined,403))
      await wait('DENIED')
      console.log('Paired-only mode refuses new pairing OK')
    }
    child.stdin.write('quit\n')
    assert.equal(await timeout(closed,'Graceful shutdown'),0)
    console.log(mode==='direct'?'Restart on same ports with software decoding and clean exit OK':'Clean shutdown OK')
  } finally {
    if(child.exitCode===null)child.kill()
    await closed
  }
}
try {
  await session('reconnect')
  await session('direct')
  await session('paired')
  await session('always')
} finally {
  assert(path.dirname(profile)===tmpdir() && path.basename(profile).startsWith('AirView-test-'))
  await rm(profile,{recursive:true,maxRetries:3})
}

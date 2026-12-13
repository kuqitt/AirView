// Exercise the C# client against a disposable loopback feed and two signed test
// builds. Do not use the real publishing key, updater profile or running app.
import {createHash, generateKeyPairSync, randomBytes, sign} from 'node:crypto'
import {execFile} from 'node:child_process'
import {createServer} from 'node:http'
import {promisify} from 'node:util'
import {once} from 'node:events'
import {setTimeout as delay} from 'node:timers/promises'
import {copyFile, cp, mkdir, mkdtemp, readFile, readdir, rm, writeFile} from 'node:fs/promises'
import path from 'node:path'
import assert from 'node:assert/strict'

const root = path.resolve(import.meta.dirname, '..')
const checks = path.join(root, '.checks')
await mkdir(checks, {recursive:true})
const temp = await mkdtemp(path.join(checks,'update-smoke-'))
const run = promisify(execFile)
const compiler = path.join(process.env.WINDIR, 'Microsoft.NET/Framework64/v4.0.30319/csc.exe')
const {privateKey,publicKey} = generateKeyPairSync('rsa',{modulusLength:2048})
const {n,e} = publicKey.export({format:'jwk'})
const base64 = v => Buffer.from(v,'base64url').toString('base64')
const key = path.join(temp, 'test.xml')
await writeFile(key,`<RSAKeyValue><Modulus>${base64(n)}</Modulus><Exponent>${base64(e)}</Exponent></RSAKeyValue>`)
const oldVersion='1.0.9', nextVersion='1.0.10'
const archive = path.join(temp,'test.zip')

async function compile(version) {
  const dir = path.join(temp,version)
  for(const sub of ['receiver','phone']) await mkdir(path.join(dir,sub),{recursive:true})
  const meta = path.join(temp,version+'.cs')
  await writeFile(meta,`[assembly:System.Reflection.AssemblyVersion("${version}.0")]`)
  const flags = ['/nologo','/platform:x64','/codepage:65001','/reference:System.Windows.Forms.dll','/reference:System.Web.Extensions.dll',
    '/resource:'+key+',AirView.UpdateKey']
  const common=[meta,path.join(root,'desktop/UpdateRelease.cs')]
  const app = path.join(dir,'AirView.exe')
  await run(compiler,[...flags,'/out:'+app,...common,...['tools/UpdateSmoke.cs','desktop/UpdateClient.cs','desktop/UpdateTransport.cs'].map(p=>path.join(root,p))],{cwd:root,windowsHide:true})
  await run(compiler,[...flags,'/target:winexe','/reference:System.IO.Compression.dll','/out:'+path.join(dir,'AirView.Update.exe'),
    ...common,path.join(root,'desktop/UpdateInstaller.cs')],{cwd:root,windowsHide:true})
  await copyFile(app,path.join(dir,'receiver/AirView 悦投.exe'))
  for(const name of ['index.html','airview.js','airview.css','phone/index.html','phone/phone.js','phone/phone.css',
    'WebView2Loader.dll','Microsoft.Web.WebView2.Core.dll','Microsoft.Web.WebView2.WinForms.dll']) await writeFile(path.join(dir,name),version)
  await writeFile(path.join(dir,'airview.js'),randomBytes(512*1024))
}

let attempt=0
const server=createServer()
try {
  await compile(oldVersion)
  await compile(nextVersion)
  await run('powershell.exe',['-NoProfile','-NonInteractive','-Command',
    `Add-Type -AssemblyName System.IO.Compression.FileSystem
     $zip=[IO.Compression.ZipFile]::Open($env:AV_TEST_ZIP,'Create')
     try {foreach($entry in Get-ChildItem -File -Recurse -LiteralPath $env:AV_TEST_SRC) {
       $name=$entry.FullName.Substring($env:AV_TEST_SRC.Length+1).Replace('\\','/')
       [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip,$entry.FullName,$name) | Out-Null
     }} finally {$zip.Dispose()}`],
    {windowsHide:true,env:{...process.env,AV_TEST_SRC:path.join(temp,nextVersion),AV_TEST_ZIP:archive}})
  const bytes=await readFile(archive)
  function manifest(version,tamper) {
    const payload=Buffer.from(JSON.stringify({version,product:'airview-desktop',platform:'win11-x64',
      file:`AirView-${version}-Win11-x64.zip`,size:bytes.length,sha256:createHash('sha256').update(bytes).digest('hex'),notes:'Smoke test'}))
    const signature=sign('sha256',payload,privateKey)
    if(tamper)signature[0]^=1
    return JSON.stringify({payload:payload.toString('base64'),signature:signature.toString('base64')})
  }
  server.on('request',(req,res)=>{
    if(req.url==='/offline/latest.json')return res.destroy()
    if(req.url.endsWith('/latest.json'))return res.end(manifest(req.url.startsWith('/current/')?oldVersion:nextVersion,req.url.startsWith('/invalid/')))
    if(req.url!==`/test/AirView-${nextVersion}-Win11-x64.zip`)return res.writeHead(404).end()
    res.writeHead(200,{'Content-Length':bytes.length})
    if(++attempt===1){
      res.write(bytes.subarray(0,4096))
      setTimeout(()=>{if(!res.destroyed)res.write(bytes.subarray(4096,32768))},300)
    }else if(attempt===2)res.end(Buffer.alloc(bytes.length))
    else res.end(bytes)
  })
  server.listen(0,'127.0.0.1')
  await once(server,'listening')
  for (const fail of [false,true]) {
    const dir=path.join(temp,fail?'rollback':'update')
    await cp(path.join(temp,oldVersion),dir,{recursive:true})
    await writeFile(path.join(dir,'personal.mp4'),'keep')
    if(fail)await writeFile(path.join(dir,'reject-launch'),'yes')
    attempt=0
    await run(path.join(dir,'AirView.exe'),[`http://127.0.0.1:${server.address().port}`],{cwd:dir,windowsHide:true,timeout:45000})
    for(let i=0;i<200;i++) {
      const files=await readdir(dir)
      if(files.includes('started')&&!files.some(name=>name.startsWith('.av-update')))break
      await delay(60)
    }
    const expected=fail?oldVersion:nextVersion
    assert.equal(await readFile(path.join(dir,'started'),'utf8'),expected)
    assert.equal(await readFile(path.join(dir,'personal.mp4'),'utf8'),'keep')
    assert.equal(await readFile(path.join(dir,'phone/phone.js'),'utf8'),expected)
    assert.equal(attempt,3)
    console.log(`Current, offline, invalid signature, cancel, corrupt ZIP, retry, ${fail?'startup rollback':'install and restart'} OK`)
  }
} catch(error){ console.error(error.stdout || error.stderr || error); process.exitCode=1 }
finally {
  server.closeAllConnections();server.close()
  if(path.dirname(temp)===checks && path.basename(temp).startsWith('update-smoke-'))await rm(temp,{recursive:true,force:true,maxRetries:5})
}

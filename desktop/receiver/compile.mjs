// A Windows-only build of the sources selected in UxPlay's CMakeLists.txt.
// Use relative paths for MinGW so the working directory can contain Chinese.
import {execFile} from 'node:child_process'
import {promisify} from 'node:util'
import {readdir,mkdir,copyFile,writeFile,readFile,access,rm} from 'node:fs/promises'
import {existsSync} from 'node:fs'
import {createHash} from 'node:crypto'
import path from 'node:path'
import {fileURLToPath} from 'node:url'
import {here,cache,prefix,prepare,revision} from './fetch.mjs'

const run=promisify(execFile)
const source=path.join(cache,'source')
// The redistributed source folder also contains the artwork and build metadata.
const standalone=existsSync(path.join(here,'airview.json'))
const project=path.resolve(here,'../..')
const icon=standalone?path.join(here,'AirView.ico'):path.join(project,'public/art/AirView.ico')
const {productName,version}=JSON.parse(await readFile(standalone?path.join(here,'airview.json'):path.join(project,'package.json'),'utf8'))
const branding=JSON.stringify({productName,version})
const executable=productName+'.exe'
const binary=path.join(cache,'AirViewReceiver.exe')
const patches=['events.patch','network.patch','geometry.patch','pairing.patch','frames.patch']
// Apply UxPlay-relative paths even when the build runs inside an AirView checkout.
// Otherwise git apply can report success while silently skipping every file.
const options={cwd:source,windowsHide:true,env:{...process.env,GIT_CEILING_DIRECTORIES:cache,PATH:path.join(prefix,'bin')+';'+process.env.PATH}}
async function command(tool,args){
  const {stderr}=await run(tool,args,options)
  if(stderr)console.error(stderr.trim())
}
export async function compile(){
  await mkdir(source,{recursive:true})
  await command('tar.exe',['-xf','../uxplay.zip','--strip-components=1'])
  for(const patch of patches)await command('git.exe',['-c','core.autocrlf=false','apply','--whitespace=nowarn',path.join(here,patch)])
  const main=await readFile(path.join(source,'uxplay.cpp'),'utf8')
  if (!main.includes('airview_geometry(') || !main.includes('airview_pair_pin(') ||
      !main.includes('video_renderer_open_frames(')) throw Error('UxPlay patches were not applied')
  const sources=['uxplay.cpp']
  for(const dir of ['lib','lib/mdnsd','lib/playfair','lib/fairplay_v2','lib/llhttp','renderers']){
    for(const file of await readdir(path.join(source,dir)))if(file.endsWith('.c')) sources.push(dir+'/'+file)
  }
  const flags=['-O2','-Ilib/llhttp','-Ilib/playfair','-Ilib/fairplay_v2','-I../ucrt64/include/glib-2.0',
    '-I../ucrt64/lib/glib-2.0/include','-I../ucrt64/include/gstreamer-1.0','-DOPENSSL_API_COMPAT=0x10101000L',
    '-DPLIST_210','-DPLIST_230','-DNOHOLD','-D_FILE_OFFSET_BITS=64','-D_REENTRANT','-DSTANDALONE']
  const tasks=[...sources]
  const workers=Array.from({length:6},async()=>{
    while(tasks.length){
      const f=tasks.shift(),cpp=f.endsWith('.cpp')
      await command(path.join(prefix,'bin',cpp?'g++.exe':'gcc.exe'),[...flags,cpp?'-std=gnu++11':'-std=gnu11','-c',f,'-o',f+'.o'])
    }
  })
  const results=await Promise.allSettled(workers)
  for(const r of results)if(r.status==='rejected')console.error(r.reason.stderr||r.reason.message)
  if(results.some(r=>r.status==='rejected'))throw Error('Receiver compilation failed')
  // Windows shows the listening process's version resources and icon in its network prompt.
  const rc=(await readFile(path.join(here,'AirView.rc'),'utf8')).replaceAll('@PRODUCT@',productName)
    .replaceAll('@VERSION@',version+'.0').replaceAll('@NUMERIC_VERSION@',version.replaceAll('.',',')+',0')
  await copyFile(icon,path.join(source,'AirView.ico'))
  await writeFile(path.join(source,'AirView.rc'),rc)
  await command(path.join(prefix,'bin','windres.exe'),['--preprocessor=gcc.exe','--preprocessor-arg=-E',
    '--preprocessor-arg=-xc','--codepage=65001','-i','AirView.rc','-O','coff','-o','AirView.res.o'])
  // Binutils passes the compiler installation path through an ANSI-only API.
  const libs='../ucrt64/lib/',gccDir=libs+'gcc/x86_64-w64-mingw32/'
  const gccVersion=(await readdir(path.resolve(source,gccDir)))[0]
  await command(path.join(prefix,'bin','g++.exe'),['-B'+libs,'-B'+gccDir+gccVersion+'/','-s','-o','../'+path.basename(binary),'AirView.res.o',...sources.map(f=>f+'.o'),
    '-lgstapp-1.0','-lgstsdp-1.0','-lgstvideo-1.0','-lgstbase-1.0','-lgstreamer-1.0','-lgio-2.0',
    '-lgobject-2.0','-lglib-2.0','-lplist-2.0','-lcrypto','-lpthread','-lwsock32','-liphlpapi','-lws2_32'])
  console.log('Built UxPlay',revision)
}

export async function build(dest){
  const files=['fetch.mjs','compile.mjs','bundle.mjs','packages.json','AirView.rc',...patches]
  const hash=createHash('sha256').update(branding).update(await readFile(icon))
  for(const file of files)hash.update(await readFile(path.join(here,file)))
  const id=hash.digest('hex'),stamp=path.join(dest,'build-id.txt')
  if(!process.argv.includes('--force')&&await readFile(stamp,'utf8').catch(()=>'')===id &&
      await access(path.join(dest,executable)).then(()=>true,()=>false))return
  await prepare()
  await compile()
  const {bundle}=await import('./bundle.mjs')
  await bundle(binary,dest,executable)
  if(!standalone)await rm(path.join(dest,'uxplay.exe'),{force:true})
  const src=path.join(dest,'source')
  await mkdir(src,{recursive:true})
  for(const file of files)await copyFile(path.join(here,file),path.join(src,file))
  await writeFile(path.join(src,'airview.json'),branding+'\n')
  await copyFile(icon,path.join(src,'AirView.ico'))
  await copyFile(path.join(cache,'uxplay.zip'),path.join(src,'uxplay.zip'))
  await copyFile(path.join(source,'LICENSE'),path.join(dest,'UxPlay-LICENSE.txt'))
  await copyFile(path.join(source,'lib/llhttp/LICENSE-MIT'),path.join(dest,'llhttp-LICENSE.txt'))
  await writeFile(path.join(src,'README.txt'),`UxPlay 1.74 - https://github.com/FDH2/UxPlay/tree/${revision}
Modified by kuqitt, 2026-12-14. Receiver and build integration: GPL-3.0-or-later, preserving upstream file licenses.
AirView modifications: Windows lifecycle, display and playback events, LAN selection, local pairing,
shared-memory BGRA frame output for the player and independent local audio gain.
Rebuild with Node.js 24+, Git, curl and bsdtar with Zstandard on Windows x64: node compile.mjs --force
Upstream sources are included in uxplay.zip. Place the archive in ../.cache/receiver/ to reuse it.
MSYS2 sources: see the sourceUrl entries in ../licenses/packages.json and the receiver-sources archive at
https://github.com/kuqitt/AirView/releases/tag/v${version}
`)
  await writeFile(stamp,id)
}
if(process.argv[1]===fileURLToPath(import.meta.url)){
  if(process.argv.includes('--compile-only'))await compile()
  else await build(path.resolve(here,'../../dist/receiver'))
}

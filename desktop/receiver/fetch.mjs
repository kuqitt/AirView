import {createHash} from 'node:crypto'
import {execFile,execFileSync} from 'node:child_process'
import {promisify} from 'node:util'
import {readFile,writeFile,mkdir,access} from 'node:fs/promises'
import {fileURLToPath} from 'node:url'
import path from 'node:path'

const exec=promisify(execFile)
export const here=fileURLToPath(new URL('.',import.meta.url))
export const cache=path.resolve(here,'../.cache/receiver')
export const prefix=path.join(cache,'ucrt64')
export const revision='5f22d59de902a3ce41c24ad76780ae5b97a53ce1'
const registry='https://repo.msys2.org/mingw/ucrt64/'
const urls=['https://mirrors.tuna.tsinghua.edu.cn/msys2/mingw/ucrt64/', registry]
const lock=path.join(here,'packages.json')
const sha=data=>createHash('sha256').update(data).digest('hex')
async function fetchChecked(file,hash,sources){
  const dst=path.join(cache,file)
  if(sha(await readFile(dst).catch(()=>''))===hash)return dst
  for(const src of sources){
    try {
      await exec('curl.exe',['-fsSL','--connect-timeout','10','--max-time','180',src,'-o',dst],{windowsHide:true})
      if(sha(await readFile(dst))===hash)return dst
      console.warn('SHA-256 mismatch:',src)
    }catch(e){console.warn(e.stderr?.trim(),src)}
  }
  throw Error('Could not download and verify '+file)
}

// Only refresh when intentionally locking a new MSYS2 snapshot.
async function refresh(names){
  const db=await fetchChecked('ucrt64.db','537fc76785d1b32691b3d645edae4acdbff0097422a2bd4c7a7c58bd187887ec',[registry+'ucrt64.db'])
  const raw=execFileSync('tar.exe',['-xOf',db],{maxBuffer:32e6,encoding:'utf8'})
  const entries=new Map()
  for(const part of raw.split('%FILENAME%\n').slice(1)){
    const [file,...props]=part.split('\n\n')
    const fields=Object.fromEntries(props.map(s=>s.split('\n')).map(([k,...v])=>[k,v]))
    const name=fields['%NAME%'][0].replace('mingw-w64-ucrt-x86_64-','')
    entries.set(name,{file,sha:fields['%SHA256SUM%'][0],license:fields['%LICENSE%']?.join(', ')||''})
  }
  const list=await readFile(lock,'utf8').then(JSON.parse).catch(()=>({}))
  for(const name of names){
    if(!entries.has(name))throw Error('Not in registry: '+name)
    list[name]=entries.get(name)
  }
  await writeFile(lock,JSON.stringify(list,null,2)+'\n')
}
export async function prepare(){
  await mkdir(cache,{recursive:true})
  const list=JSON.parse(await readFile(lock,'utf8'))
  await fetchChecked('uxplay.zip','9c4b58b9fb87869cf2d2fc6f4b3b91042f38cdb0dc1fa6d497848308dbcb0d49',[`https://codeload.github.com/FDH2/UxPlay/zip/${revision}`])
  const queue=Object.entries(list)
  const workers=Array.from({length:5},async()=>{
    while(queue.length){
      const [name,{file,sha:hash}]=queue.shift()
      const marker=path.join(cache,hash+'.files')
      if(await access(marker).then(()=>true,()=>false)) continue
      const archive=await fetchChecked(file,hash,urls.map(url=>url+file))
      const opts={cwd:cache,maxBuffer:12e6,windowsHide:true}
      await exec('tar.exe',['-xf',archive,'--no-same-owner','-k','ucrt64/'],opts)
      const {stdout}=await exec('tar.exe',['-tf',archive],opts)
      await writeFile(marker,stdout)
      console.log('Prepared',name)
    }
  })
  const results=await Promise.allSettled(workers)
  for(const result of results)if(result.status==='rejected')throw result.reason
  return list
}
if(process.argv[1]===fileURLToPath(import.meta.url)){
  if(process.argv[2]==='--lock')await refresh(process.argv.slice(3))
  await prepare()
}

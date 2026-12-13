import {mkdir, readFile, writeFile} from 'node:fs/promises'

const views={home:'首页',cast:'投屏',mirror:'镜像',library:'影音库',player:'播放',remote:'遥控',transfer:'传片',light:'浅色'}
const cards=await Promise.all(Object.entries(views).map(async ([id,title],i)=>{
  const photo=(await readFile(`design/${id}.jpg`)).toString('base64')
  return `<img alt="${title}" src="data:image/jpeg;base64,${photo}" ${i?'hidden':''}>`
}))
const buttons=Object.values(views).map((title,i)=>`<button aria-pressed="${!i}">${title}</button>`)
await mkdir('.checks',{recursive:true})
await writeFile('.checks/showcase.html',`<!doctype html>
<html lang="zh-CN"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
<title>AirView 悦投</title><style>
body{margin:0}nav{display:flex;gap:4px;flex-wrap:wrap;margin-bottom:10px}button{cursor:pointer;min-height:32px;flex:1 1 auto;font:500 13px var(--font-sans);color:var(--muted-foreground);background:none;border:none;padding:4px 9px;border-radius:var(--radius);white-space:nowrap}button:hover{color:var(--foreground);background:var(--muted)}button[aria-pressed=true]{background:var(--foreground);color:var(--background)}img{width:100%;display:block;aspect-ratio:1370/878;object-fit:contain;border-radius:var(--radius)}img[hidden]{display:none}
@media(max-width:480px){nav{display:grid;grid-template-columns:repeat(4,1fr)}}
</style></head><body><nav>${buttons.join('')}</nav><main>${cards.join('')}</main>
<script>const buttons=[...document.querySelectorAll('button')];buttons.forEach((b,i)=>b.onclick=()=>buttons.forEach((other,j)=>{other.setAttribute('aria-pressed',String(i===j));document.images[j].hidden=i!==j}))</script></body></html>`)

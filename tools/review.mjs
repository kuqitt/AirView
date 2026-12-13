import { chromium } from 'playwright-core'
import { pathToFileURL } from 'node:url'
import { mkdir, writeFile } from 'node:fs/promises'
import path from 'node:path'
import assert from 'node:assert/strict'

const out='design'
const browser=await chromium.launch({channel:'msedge',headless:true})
const index=pathToFileURL(path.resolve('dist/index.html')).href
const catalog=[]
const issues=[]
await mkdir(out,{recursive:true})
const desktop={width:1370,height:878}
const tab=await browser.newPage({viewport:desktop})
tab.setDefaultTimeout(4000)
tab.on('pageerror', e=>issues.push(e.message))
tab.on('requestfailed',req=>{if(req.failure().errorText!=='net::ERR_ABORTED')issues.push(req.url())})
const select=name=>tab.getByRole('button',{name,exact:true}).first().click()
async function visit(id){await tab.goto(`${index}#${id}`);await tab.locator('.app').waitFor()}
async function shot(file,label){
  await tab.mouse.move(0,0)
  const bad=await tab.evaluate(async()=>{
    await document.fonts.ready
    await Promise.all([...document.images].map(img=>img.decode().catch(()=>{})))
    return [...document.images].filter(i=>!i.naturalWidth).map(i=>i.src)
  })
  issues.push(...bad)
  const overflow=await tab.evaluate(()=>[...document.querySelectorAll('body, .work, main, .content, .transport, dialog[open]')].filter(el=>el.scrollWidth-el.clientWidth>2).map(el=>el.className||el.tagName))
  if(overflow.length)issues.push(file+': '+overflow.join('/'))
  await tab.screenshot({path:path.join(out,file+'.jpg'), quality:92,animations:'disabled'})
  catalog.push([file,label]);console.log(file)
}
try {
  await visit('home');await shot('home','首页')
  await select('连接指南');await shot('guide','连接指南');await tab.keyboard.press('Escape')
  await select('开始投屏');await shot('cast','无线投屏')
  await select('模拟连接');await shot('request','首次连接')
  await select('拒绝');await shot('declined','拒绝请求');await select('重新请求')
  await select('允许连接');await shot('connected','已连接')
  await select('模拟掉线');await shot('offline','连接中断');await select('重新连接');await shot('retry','正在重连')
  await select('预览镜像');await shot('mirror','屏幕镜像')
  assert.equal(await tab.getByLabel('播放进度').count(),0)
  await tab.getByRole('slider',{name:'音量'}).focus();await tab.keyboard.press('Control+h')
  await tab.getByRole('button',{name:'恢复画面'}).waitFor();await shot('privacy','隐私遮屏');await tab.keyboard.press('Escape')
  await select('旋转画面');await tab.locator('.rotated').waitFor();await shot('rotate','画面旋转')
  await select('返回');await select('连接诊断');await shot('diagnostics','连接诊断');await tab.keyboard.press('Escape')
  await select('管理设备');await shot('devices','设备管理');await select('完成')
  await select('Android');await shot('android','安卓镜像')
  await select('视频投放');await shot('dlna','App 内投放');await select('模拟连接');await select('预览播放');await shot('casting','视频投放');await select('返回')
  await select('音频');await select('模拟连接');await select('预览试听');await shot('music','音频接收');await select('返回');await select('iPhone / iPad')
  for(const [id,title] of [['library','影音库'],['history','观看历史'],['favorites','我的收藏'],['transfer','文件传输'],['remote','手机遥控']]){
    await visit(id);await shot(id,title)
    if(id==='library'){
      await select('媒体来源');await shot('sources','本地与 NAS');await select('添加 NAS');await shot('nas','添加 NAS 共享');await tab.keyboard.press('Escape')
      await select('长安夜行录 详情');await shot('detail','详情与选集');await tab.keyboard.press('Escape')
      await select('播放 巅峰对决');await shot('live','直播');assert.equal(await tab.getByLabel('播放进度').count(),0);await select('返回')
    } else if(id==='transfer') {
      await select('预览手机网页');await shot('send','手机选片');await select('返回文件传输')
      await select('选择视频');await shot('receive','电脑选片')
    }
  }
  await tab.setViewportSize({width:390,height:844});await visit('phone');await shot('phone','手机端遥控器')
  await select('列表');await shot('phonequeue','手机端节目单');await tab.keyboard.press('Escape')
  await select('定时');await shot('timer','晚安定时');await tab.keyboard.press('Escape')
  await tab.setViewportSize(desktop);await visit('player');await shot('player','播放器')
  for(const [label,file] of [['播放列表','queue'],['倍速','speed'],['画面','display'],['字幕','subtitle'],['声音','audio'],['场景模式','scenes']]){
    await select(label);await shot(file,label);await select('关闭面板')
  }
  await tab.getByRole('button',{name:'悬浮小窗'}).click({button:'right'});await shot('minisetup','小窗设置');await select('关闭面板')
  await visit('home')
  for(const [label,file] of [['打开文件','open'],['链接播放','link']]){await tab.locator('.shortcut').filter({hasText:label}).click();await shot(file,label);await tab.keyboard.press('Escape')}
  await visit('settings')
  for(const [i,n] of ['常规','投屏与隐私','画面','声音与字幕','自动化','快捷键','关于'].entries()){
    await select(n);await shot('settings-'+i,'设置 · '+n)
  }
  await select('常规');await select('浅色');await visit('home');await shot('light','浅色主题')
  await visit('settings');await select('深色');await visit('home');await tab.setViewportSize({width:930,height:635});await shot('compact','小尺寸窗口')
  await tab.setViewportSize({width:2560,height:1392});await shot('wide','2K 桌面')
  await tab.setViewportSize(desktop);await visit('player');await select('悬浮小窗');await tab.setViewportSize({width:470,height:290});await shot('mini','悬浮小窗')
  assert.deepEqual([...new Set(issues)],[])
  const groups={home:'首页与投屏',library:'影音库',transfer:'文件传输',remote:'手机遥控',player:'播放器', 'settings-0':'设置',light:'主题与窗口'}
  const nav=Object.entries(groups).map(([file,title])=>`<a href="#${file}">${title}</a>`).join('')
  const pages=catalog.map(([file,name])=>`${groups[file]?`<h2 id="${file}">${groups[file]}</h2>`:''}<a href="${file}.jpg"><img loading="lazy" src="${file}.jpg" alt="${name}"><strong>${name}</strong></a>`).join('\n')
  await writeFile(path.join(out,'index.html'),`<!doctype html><html lang="zh-CN"><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><title>AirView 悦投 · 界面总览</title>
    <style>body{max-width:1660px;margin:auto;padding:22px;font:16px/1.5 'Segoe UI','Microsoft YaHei',sans-serif;background:#101114;color:#fafafa}header{display:flex;align-items:center;gap:14px}header img{width:43px}h1{font-size:24px}main{display:grid;grid-template-columns:repeat(auto-fit,minmax(min(525px,100%),1fr));gap:30px 22px}a{color:inherit;text-decoration:none}main img{display:block;width:100%;aspect-ratio:1370/878;object-fit:contain;background:#191a1e;border-radius:8px;outline:1px solid #ffffff20;margin-bottom:10px}a:hover{color:coral}p{color:#adb1bd;margin:4px 0 24px}</style>
    <style>nav{display:flex;flex-wrap:wrap;gap:8px 24px;padding:14px 0;border-block:1px solid #ffffff18;background:#101114;position:sticky;top:0;z-index:1}nav a{font-size:14px}p a{color:#ff825f}h2{grid-column:1/-1;margin:24px 0 -10px;font-size:20px;scroll-margin-top:110px}a:focus-visible{outline:2px solid coral;outline-offset:4px}</style>
    <header><img src="../public/art/airview.png" alt=""><h1>AirView 悦投 · V3.0 界面总览</h1></header><p>${catalog.length} 个页面与操作状态 · 点击查看原图 · <a href="../dist/index.html">进入交互预览</a></p><nav>${nav}</nav><main>${pages}</main></html>`)
}finally{await browser.close()}

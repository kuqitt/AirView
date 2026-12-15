// Exercise the built desktop UI with isolated WebView messages. Real TLS, media
// and USB transport have separate Windows integration tests.
import assert from 'node:assert/strict'
import path from 'node:path'
import {pathToFileURL} from 'node:url'
import {chromium} from 'playwright-core'

const root=path.resolve(process.argv[2] || 'dist')
const browser=await chromium.launch({channel:'msedge',headless:true})
const errors=[]
try {
  for(const [width,height,theme] of [[1366,768,'dark'],[925,660,'light'],[520,740,'dark']]) {
    const page=await browser.newPage({viewport:{width,height}})
    page.setDefaultTimeout(3500)
    page.on('pageerror',e=>errors.push(e.message))
    page.on('requestfailed',r=>errors.push('failed: '+path.basename(r.url())))
    await page.addInitScript(theme=>{
      localStorage.setItem('airview.preview.options',JSON.stringify({theme,castMethod:2}))
      const bridge=window.chrome.webview=new EventTarget()
      window.actions=[]
      bridge.postMessage=value=>{if(typeof value==='string')window.actions.push(value)}
    },theme)
    const push=(type,value)=>page.evaluate(data=>window.chrome.webview.dispatchEvent(new MessageEvent('message',{data})),{type,value})
    const button=name=>page.getByRole('button',{name,exact:true})
    const sent=async(channel,action)=>{
      const value=await page.evaluate(channel=>window.actions.filter(x=>x.startsWith(channel+':')).at(-1),channel)
      assert.equal(JSON.parse(value.slice(channel.length+1)).action,action)
    }
    async function layout(label) {
      await page.evaluate(()=>Promise.all([...document.images].map(i=>i.decode())))
      const overflow=await page.evaluate(()=>[...document.querySelectorAll('.avcast-root, .avcast-root section, .avcast-root button, .android-top, .android-actions, .android-meta, .android-device')]
        .filter(el=>el.scrollWidth>el.clientWidth+2 || el.getBoundingClientRect().right>innerWidth+2).map(el=>el.className))
      assert.deepEqual(overflow,[],`${width} ${label}: ${overflow.join(',')}`)
      if(process.argv.includes('--shots'))await page.screenshot({path:`.checks/casting-${label}-${width}.png`})
    }
    await page.goto(pathToFileURL(path.join(root,'index.html')).href+'#cast')
    await button('显示配对码').waitFor()
    const idle={state:'idle',apk:true,address:'192.168.1.25',message:'',uri:'',device:'',id:'',paired:false}
    await push('android',idle)
    await button('获取安卓版').waitFor();await layout('idle')
    await button('获取安卓版').click();await sent('android','download')
    const expires=new Date(Date.now()+180000).toISOString()
    await push('android',{...idle,state:'download',uri:'http://192.168.1.25:7106/'+'1'.repeat(64)+'/AirView-Android.apk',expires})
    await page.getByRole('img',{name:'悦投安卓版安装包下载码'}).waitFor()
    await button('已安装，去配对').click();await sent('android','start')
    const ready={...idle,state:'ready',uri:'airview://mirror?v=1&host=192.168.1.25&port=7106&pin='+'2'.repeat(64)+'&token='+'3'.repeat(64),paired:true,expires}
    await push('android',ready)
    await page.getByRole('img',{name:'悦投安卓镜像配对码'}).waitFor()
    const qr=await page.getByRole('img',{name:'悦投安卓镜像配对码'}).boundingBox()
    assert.ok(qr && qr.y>=56 && qr.y+qr.height<=height, 'Pairing QR not fully visible')
    await layout('qr')
    await page.locator('.android-panel').getByRole('button',{name:'连接诊断'}).click();await page.getByRole('switch',{name:'安卓无线镜像'}).waitFor()
    await page.keyboard.press('Escape');await page.getByRole('dialog').waitFor({state:'hidden'})
    const offer={...idle,state:'pending',id:'one',device:'AirView Android Test Device ' + 'X'.repeat(32)}
    await push('android',offer)
    await button('拒绝').waitFor();await page.keyboard.press('Escape');await sent('android','reject')
    await push('android',ready);await push('android',{...offer,id:'two'})
    await button('允许本次镜像').click();await sent('android','approve')
    await push('android',{...offer,state:'streaming',width:1080,height:1920,audio:true})
    await button('遮屏').click();await sent('android','hide');await layout('live')
    await button('结束镜像').click();await sent('android','disconnect')
    await push('android',ready);await button('USB 有线').click();await sent('android','stop')
    await push('android',idle);await button('下载 USB 组件').click();await sent('usb','install')
    await push('usb',{installed:true,state:'idle',message:'请选择要镜像的手机。',devices:[{name:'待授权设备',status:'unauthorized'},{name:'Android '.repeat(7),status:'device'}]})
    await page.getByText('待手机授权').waitFor();await layout('usb')
    await button('开始 USB 镜像').click();await sent('usb','start')
    await push('usb',{installed:true,state:'running',message:'正在通过 USB 镜像。',devices:[]})
    await button('停止镜像').click();await sent('usb','stop')
    await page.locator('.avcast-wired').getByText('视频投放').click()
    await button('开启接收').click();await sent('dlna','start')
    await push('dlna',{kind:'state',active:true,recentSearch:true,name:'客厅电脑',address:idle.address,current:null,pending:null,message:''})
    await page.getByText(/最近 30 秒/).waitFor();await button('重新广播').click();await sent('dlna','announce')
    await layout('tv');await page.close()
  }
  assert.deepEqual(errors,[])
  console.log('Cast UI OK: install and pairing QR, consent, privacy, USB device selection, DLNA and layout at 1366, 925 and 520 px.')
} finally { await browser.close() }

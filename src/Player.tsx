import {useEffect,useState} from 'react'
import {clock,media, type Value} from './media'
import {Button,Icon,IconButton,Poster,Range,Toggle,useApp} from './ui'
import {Caption} from './Shell'
import './player.css'

const drawers={queue:'播放列表',speed:'播放速度',audio:'声音',display:'画面',subtitle:'字幕',scene:'场景模式',mini:'悬浮小窗'}
type Panel = keyof typeof drawers
const modes={local:'电脑独立播放',mirror:'屏幕镜像',cast:'视频投放 · 锁屏效果待确认',live:'直播',audio:'音频接收'}
const scenes=['影院','手机','直播','工作','低延迟','晚安','音乐']
const actions=['play','seekBack','seekForward','louder','quieter','mute','full','mini','hide']
const defaults=['Space','Left','Right','Up','Down','M','F','P','Ctrl + H']

function ControlsPanel({panel,close}:{panel:Panel;close:()=>void}){
  const {current,play,episode,prefs,setPref,mode,command,win,open}=useApp()
  const item=media[current]
  function options(key:string,title:string,opts:Value[]){
    return <div className="stack player-field"><span>{title}</span><div className="choices">{opts.map((o,i)=><button key={String(o)} aria-pressed={(prefs[key]??opts[0])===o} onClick={()=>setPref(key,o)}>{String(o)}{key==='speed'?'x':''}{key==='subtitleColor'&&<i style={{background:['white','#ffe293','#95ffee'][i]}}/>}</button>)}</div></div>
  }
  function slider(key:string,title:string,min=0,max=100,unit='%',fallback=0){
    const v=Number(prefs[key]??fallback)
    return <div className="stack player-field"><div className="row"><span className="grow">{title}</span>{v}{unit}</div><Range label={title} value={v} min={min} max={max} onChange={x=>setPref(key,x)}/></div>
  }
  function toggle(key:string,title:string){
    return <div className="row"><span className="grow">{title}</span><Toggle label={title} checked={!!prefs[key]} onChange={v=>setPref(key,v)}/></div>
  }
  return <aside className="player-menu stack" aria-label={drawers[panel]}>
    <div className="row"><h3 className="grow">{drawers[panel]}</h3><IconButton icon="close" label="关闭面板" onClick={close}/></div>
    {panel==='queue'&&<>
      {item.episodes&&<div className="episodes">{Array.from({length:item.episodes},(_,i)=><button aria-pressed={episode===i+1} key={i} onClick={()=>{play(current,mode,i+1);close()}}>{i+1}</button>)}</div>}
      <div>{media.map(m=><button key={m.id} className="queue-item row" aria-pressed={m.id===current} onClick={()=>{play(m.id,m.type==='直播'?'live':'local');close()}}><div><Poster id={m.id}/></div><span className="grow">{m.title}<small>{m.type} · {clock(m.length)}</small></span>{m.id===current&&<Icon name="audio-lines"/>}</button>)}</div>
    </>}
    {panel==='speed'&&options('speed','倍速',[.5,.75,1,1.25,1.5,1.75,2,3])}
    {panel==='subtitle'&&<>{toggle('subtitle','显示字幕')}{options('subtitleTrack','字幕轨道',['简体中文','英文','双语'])}{slider('subtitleSize','字号',12,48,' px',22)}{options('subtitleColor','字幕颜色',['白色','暖黄','浅青'])}{slider('captionOffset','字幕延迟',-5,5,' 秒')}<Button icon="folder_open" onClick={()=>setPref('externalCaption',true)}>{prefs.externalCaption?'示例字幕.srt':'加载外挂字幕示例'}</Button></>}
    {panel==='audio'&&<>{options('audio','输出设备',['系统默认','扬声器','耳机','显示器音频'])}{slider('volume','音量')}{slider('audioDelay','音画同步',-1000,1000,' ms')}{toggle('voice','人声增强')}{toggle('nightVolume','夜间音量均衡')}</>}
    {panel==='display'&&<>{options('ratio','画面比例',['自适应','原始比例','填满屏幕','智能裁边','自定义'])}{prefs.ratio==='自定义'&&slider('zoom','缩放',50,200,'%',100)}{slider('brightness','亮度',20,150,'%',100)}{slider('contrast','对比度',0,150,'%',100)}{slider('color','饱和度',0,180,'%',100)}{slider('sharpness','锐化')}{toggle('superResolution','超分辨率')}</>}
    {panel==='scene'&&<div className="choices">{scenes.map(name=><button key={name} aria-pressed={name===(prefs.scene??'影院')} onClick={()=>{
      setPref('scene',name);close()
      if(name==='工作'&&!win.mini) command('mini')
      if(name==='晚安')open('timer')
      if(name==='直播')play(10,'live')
      if(name==='音乐')play(9,'audio')
      if(name==='低延迟')setPref('quality',name)
      if(name==='手机')play(2,'mirror')
      if(name==='影院'&&mode!=='local')play(0)
    }}>{name}</button>)}</div>}
    {panel==='mini'&&<>{slider('opacity','画面不透明度',30,100,'%',100)}{toggle('snap','贴边吸附')}{toggle('passThrough','鼠标穿透预览')}<Button icon="picture_in_picture_alt" onClick={()=>{close();command('mini')}}>进入小窗</Button></>}
  </aside>
}

export default function Player(){
  const {current,mode,episode,prefs,setPref,position,seek,pause,paused,play,command,win,leave,open,favorites,star}=useApp()
  const [panel,select]=useState<Panel|null>(null),[covered,hide]=useState(false),[rotated,rotate]=useState(false)
  const [savedVolume,saveVolume]=useState(60)
  const item=media[current],volume=Number(prefs.volume),mini=win.mini
  const mirror=mode==='mirror',audio=mode==='audio',live=mode==='live',fav=favorites.includes(current),android=prefs.castMethod===2
  const title=mirror?(android?'小米 14':'iPhone 15 Pro'):item.title+(item.episodes?` · 第 ${episode} 集`:'')
  const toggle=(key:Panel)=>select(panel===key?null:key)
  function mute(){if(volume)saveVolume(volume);setPref('volume',volume?0:savedVolume)}
  function next(){
    if(item.episodes&&episode<item.episodes)return play(current,mode,episode+1)
    const id=(current+1)%media.length
    play(id,media[id].type==='直播'?'live':'local')
  }
  useEffect(()=>{
    function hotkey(e:KeyboardEvent){
      if(document.querySelector('dialog[open]'))return
      if(e.target instanceof HTMLInputElement&&(e.target.type!=='range'||e.key.startsWith('Arrow')))return
      if(e.key==='Escape'&&(covered||panel)){e.preventDefault();hide(false);select(null);return}
      const key=e.key===' '?'Space':e.key.startsWith('Arrow')?e.key.slice(5):e.key.toUpperCase()
      const combo=[e.ctrlKey&&'Ctrl',e.altKey&&'Alt',e.shiftKey&&'Shift',e.metaKey&&'Win',key].filter(Boolean).join(' + ')
      const idx=actions.findIndex((action,i)=>(prefs['hotkey.'+action]??defaults[i])===combo)
      if(idx<0)return
      e.preventDefault()
      if(idx===0&&!mirror)pause()
      if((idx===1||idx===2)&&!mirror&&!live)seek(Math.min(item.length,Math.max(0,position+(idx===1?-10:10))))
      if(idx===3||idx===4)setPref('volume',Math.min(100,Math.max(0,volume+(idx===3?5:-5))))
      if(idx===5)mute()
      if(idx===6||idx===7){select(null);command(idx===6?'fullscreen':'mini')}
      if(idx===8)hide(!covered)
    }
    window.addEventListener('keydown',hotkey,true)
    return ()=>window.removeEventListener('keydown',hotkey,true)
  })
  const grade=`brightness(${prefs.brightness??100}%) contrast(${prefs.contrast??100}%) saturate(${prefs.color??100}%)`
  const zoom=prefs.ratio==='自定义'?Number(prefs.zoom??100)/100:prefs.ratio==='智能裁边'?1.1:1
  const track=prefs.subtitleTrack,sub=current===0?['从这里看，地球好安静。','Earth is so quiet from here.']:['我们出发吧。','Let’s go.']
  const tool=(name:Panel,icon:string)=><IconButton icon={icon} size={20} label={drawers[name]} aria-pressed={panel===name} onClick={()=>toggle(name)}/>
  return <div className={`player ${mini?'mini':''}`}>
    <div className="screen" onClick={()=>{if(panel)select(null);else if(!mirror)pause()}} onDoubleClick={()=>command('fullscreen')}>
      {audio?<div className="sound-art stack"><div><Poster id={current}/></div><h1>{title}</h1><p>AirPlay · iPad Air</p></div>:
        <div className={'frame '+(mirror&&!rotated?'portrait':'')+(prefs.ratio==='填满屏幕'?' fill':'')} style={{filter:grade,opacity:mini?Number(prefs.opacity??100)/100:1,scale:zoom}}>
          {mirror?<img className={rotated?'rotated':''} src="./art/portrait.png" alt="镜像画面预览"/>:current===0?<img src="./art/orbit.png" alt={title}/>:<Poster id={current}/>}
        </div>}
      {prefs.subtitle&&!mirror&&!live&&!audio&&!mini&&<div className="captions" style={{fontSize:Number(prefs.subtitleSize),color:prefs.subtitleColor==='暖黄'?'#ffe293':prefs.subtitleColor==='浅青'?'#95ffee':'#fff'}}>{track!=='英文'&&sub[0]}{track==='双语'&&<br/>}{(track==='英文'||track==='双语')&&sub[1]}</div>}
    </div>
    {!mini?<Caption><IconButton icon="arrow_back" label="返回" size={21} onClick={leave}/><h3 className="ellipsis">{title}</h3><span className="play-source">{modes[mode]} · 预览</span></Caption>:
      <div className="mini-caption row" onMouseDown={e=>{if(!(e.target as Element).closest('button'))command('drag')}}><strong className="grow ellipsis">{title}</strong><IconButton label="窗口置顶" icon="push_pin" aria-pressed={win.pinned} onClick={()=>command('pin')}/><IconButton label="还原窗口" icon="maximize" onClick={()=>command('mini')}/><IconButton label="退出播放" icon="close" onClick={leave}/></div>}
    <div className="transport">
      {!mirror&&!live&&<Range label="播放进度" value={position} max={item.length} onChange={seek}/>}
      <div className="row controls">
        {mirror?<><IconButton icon="rotate-cw" label="旋转画面" onClick={()=>rotate(!rotated)}/>{!mini&&<span>正在镜像 · 锁屏会中断</span>}</>:<>
          <IconButton label={paused?'播放':'暂停'} icon={paused?'play_arrow':'pause'} size={31} onClick={pause}/>
          {!live&&!mini&&<IconButton label="下一个" icon="skip_next" size={26} onClick={next}/>}
          {live?<span className="row"><i className="dot"/>直播中</span>:<div className="elapsed">{clock(position)} <span>/ {clock(item.length)}</span></div>}
        </>}
        <div className="grow"/>
        <div className="audio-level row"><IconButton icon={volume?'volume_up':'volume_off'} label={volume?'静音':'取消静音'} size={20} onClick={mute}/><Range label="音量" value={volume} onChange={v=>setPref('volume',v)}/></div>
        {!mini&&<>{!mirror&&!live&&<button className="speed-btn" onClick={()=>toggle('speed')}>{prefs.speed===1?'倍速':prefs.speed+'x'}</button>}
          {!mirror&&<IconButton icon={fav?'favorite':'favorite_border'} label={fav?'取消收藏':'收藏'} aria-pressed={fav} onClick={()=>star(current)}/>}
          {tool('audio','headphones')}{!audio&&tool('display','tune')}{!mirror&&!audio&&!live&&tool('subtitle','subtitles')}
          {tool('scene','layers')}
          <IconButton icon="moon" label="晚安定时" aria-pressed={prefs.timer!=='关闭'} onClick={()=>{select(null);open('timer')}}/>
          {mirror?<IconButton icon="link_off" label="断开镜像" onClick={leave}/>:tool('queue','list-video')}
        </>}
        <IconButton icon="visibility_off" label="隐私遮屏" onClick={()=>hide(true)}/>
        <IconButton icon="picture-in-picture-2" label={mini?'还原窗口':'悬浮小窗'} title={mini?'还原窗口':'悬浮小窗 · 右键调整小窗设置'} onClick={()=>{select(null);command('mini')}} onContextMenu={e=>{e.preventDefault();if(!mini)toggle('mini')}}/>
        <IconButton icon={win.fullscreen?'fullscreen_exit':'fullscreen'} label={win.fullscreen?'退出全屏':'全屏'} size={21} onClick={()=>command('fullscreen')}/>
      </div>
    </div>
    {panel&&!mini&&<ControlsPanel panel={panel} close={()=>select(null)}/>}
    {covered&&<div className="privacy"><Button icon="visibility" onClick={()=>hide(false)}>恢复画面</Button></div>}
  </div>
}

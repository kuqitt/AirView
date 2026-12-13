import {useEffect,useRef,useState,type MouseEvent} from 'react'
import {appInfo,dialogTitles,pages,type Page,type Modal} from './media'
import {airPlayNameIssue,useAirPlayStatus} from './AirPlayStatus'
import {Button,Icon,IconButton,useApp} from './ui'
import {Details,Home,Library} from './Library'
import Casting,{Diagnostics,Guide} from './Casting'
import Transfer,{OpenMedia,Sources} from './Transfer'
import Remote,{SleepTimer} from './Remote'
import Settings from './Settings'
import {PhonePage} from './PhoneHub'
import {DeskDialog,DeskLibrary} from './DeskLibrary'
import {UpdatePanel, useUpdateBadge} from './Update'

const primary=[['home','home'],['cast','cast'],['player','monitor-play'],['remote','settings_remote']] as const
const personal=[['library','video_library'],['history','history'],['favorites','favorite_border'],['transfer','send']] as const
function NavItem({to,icon}:{to:Page;icon:string}){
  const {page,go}=useApp()
  return <button className="nav-entry row" title={pages[to]} onClick={()=>go(to)} aria-current={page===to?'page':undefined}><Icon name={icon} size={20}/><span>{pages[to]}</span></button>
}
function SideBar(){
  const {go,open,command,airplay}=useApp()
  const about=appInfo(airplay.state==='preview')
  const badge=useUpdateBadge()
  return <aside className="side">
    <div className="logo row" onMouseDown={e=>{if(e.button===0)command('drag')}}>
      <button onMouseDown={e=>e.stopPropagation()} onClick={()=>go('home')} className="row" title="AirView 悦投"><img width="37" height="37" src="./art/airview.png" draggable="false" alt=""/><b>AirView</b></button>
    </div>
    <nav className="nav stack">{primary.map(([to,icon])=><NavItem key={to} to={to} icon={icon}/>)}</nav>
    <div className="nav-heading">我的媒体</div>
    <nav className="nav stack">{personal.map(([to,icon])=><NavItem key={to} to={to} icon={icon}/>)}</nav>
    <div className="grow"/>
    <nav className="nav bottom-nav stack">
      <button className="nav-entry row" title="使用帮助" onClick={()=>open('help')}><Icon name="circle-help" size={20}/><span>使用帮助</span></button>
      <NavItem to="settings" icon="settings"/>
    </nav>
    <button className="version row" onClick={()=>open('preview')} title={badge?`${about.edition} · ${badge}`:about.title}>
      <span>悦投</span><span className={badge?'update-badge':undefined}>{badge||about.badge}</span>
    </button>
  </aside>
}
export function Caption({children}:{children?:React.ReactNode}){
  const {command,win}=useApp()
  const drag=(e:MouseEvent)=>{if(e.button===0&&!(e.target as HTMLElement).closest('button,input,select,a'))command('drag')}
  return <div className="caption row" onMouseDown={drag} onDoubleClick={e=>{if(!(e.target as HTMLElement).closest('button,input,select'))command('maximize')}}>
    {children}<div className="grow"/>
    <div className="window-tools row">
      <IconButton label={win.pinned?'取消置顶':'窗口置顶'} icon={win.pinned?'pin-off':'push_pin'} aria-pressed={win.pinned} onClick={()=>command('pin')} size={16}/>
      <div className="divide"/>
      <IconButton label="最小化" icon="remove" size={17} onClick={()=>command('minimize')}/>
      <IconButton label={win.maximized?'还原':'最大化'} icon={win.maximized?'filter_none':'crop_square'} size={15} onClick={()=>command('maximize')}/>
      <IconButton label="关闭窗口" icon="close" size={18} onClick={()=>command('close')}/>
    </div>
  </div>
}
function TopBar(){
  const {page,go,prev,open,search,query}=useApp()
  const [term,setTerm]=useState(page==='search'?query:'')
  useEffect(()=>{if(page!=='search')setTerm('')},[page])
  return <header className="topbar">
    <Caption>
      <div className="page-title row">{page!=='home'&&<IconButton label="返回" icon="arrow_back" onClick={prev}/>}<h1>{pages[page]}</h1></div>
      {page==='library'&&<div className="row library-tools"><Button icon="server" onClick={()=>open('sources')}>媒体来源</Button><Button icon="add" kind="primary" onClick={()=>open('file')}>添加影片</Button></div>}
      <div className="grow"/>
      <form className="search row" onSubmit={e=>{e.preventDefault();if(term.trim())search(term.trim());else go('library')}}>
        <Icon name="search" size={17}/><input type="text" placeholder="搜索影音库" aria-label="搜索影音库" value={term} onChange={e=>setTerm(e.target.value)} maxLength={50}/>
        {term&&<IconButton icon="close" label="清除搜索" size={15} onClick={()=>{setTerm('');if(page==='search')go('library')}}/>}
      </form>
      <IconButton label="连接诊断" icon="wifi" size={19} onClick={()=>open('diagnostics')}/>
    </Caption>
  </header>
}
const scrollPositions=new Map<Page,number>()
export default function Shell(){
  const {page,open,go,prefs,deck}=useApp()
  return <div className="shell">
    <SideBar/><div className="work"><TopBar/>
      <main key={page} ref={el=>{if(el)el.scrollTop=scrollPositions.get(page)??0}} onScroll={e=>scrollPositions.set(page,e.currentTarget.scrollTop)}>
        <div className="content">
          {page==='home'?<Home/>:page==='cast'?<Casting/>:page==='settings'?<Settings/>:
            deck?(['transfer','remote','phone'].includes(page)?<PhonePage transfer={page==='transfer'}/>:<DeskLibrary/>):
            page==='transfer'?<Transfer/>:page==='remote'?<Remote/>:<Library/>}
        </div>
      </main>
      <footer className="row"><button onClick={()=>open('diagnostics')} title={deck?.system.address} className="row"><Icon name="settings_ethernet" size={15}/>{deck?.system.network??'有线网络'}</button><i className="divide"/><button onClick={()=>go('settings')} className="row"><Icon name="desktop_windows" size={15}/>{prefs.display}</button><div className="grow"/><button className="row" onClick={()=>open('timer')}><Icon name="moon" size={15}/>晚安定时{prefs.timer!=='关闭'&&` · ${prefs.timer}`}</button></footer>
    </div>
  </div>
}
function Rename(){
  const {prefs,setPref,open}=useApp()
  const {active,busy}=useAirPlayStatus()
  const [name,edit]=useState(String(prefs.name))
  const issue=airPlayNameIssue(name.trim())
  return <form className="stack" onSubmit={e=>{e.preventDefault();if(!issue){setPref('name',name.trim());open(null)}}}>
    <input type="text" aria-label="设备名称" value={name} autoFocus aria-invalid={!!issue} aria-describedby="name-hint" onChange={e=>edit(e.target.value)}/>
    <p id="name-hint" role="status" className="muted">{issue||(active||busy?'重新开启接收后，手机上会显示新名称。':'可使用文字、数字、空格、短横线和下划线。')}</p>
    <div className="row modal-actions"><Button type="button" onClick={()=>open(null)}>取消</Button><Button kind="primary" disabled={!!issue}>保存</Button></div>
  </form>
}
export function Dialog({modal,id}:{modal:NonNullable<Modal>;id:number}){
  const {open,forget,go,airplay,deck}=useApp()
  const about=appInfo(airplay.state==='preview')
  const title=modal==='preview'?about.title:deck&&modal==='file'?'添加影音文件':dialogTitles[modal]
  const box=useRef<HTMLDialogElement>(null)
  useEffect(()=>{const node=box.current!;node.showModal();return ()=>node.close()},[])
  return <dialog ref={box} className="modal" aria-label={title} onCancel={e=>{e.preventDefault();open(null)}} onClick={e=>{if(e.target===e.currentTarget)open(null)}}>
    <div className="dialog-inner"><div className="row dialog-head"><h2 className="grow">{title}</h2><IconButton label="关闭" icon="close" onClick={()=>open(null)}/></div>
      {deck&&['file','link','detail','sources','timer'].includes(modal)?<DeskDialog modal={modal} index={id}/>:
        modal==='rename'?<Rename/>:modal==='guide'?<Guide/>:modal==='diagnostics'?<Diagnostics/>:modal==='detail'?<Details id={id}/>:modal==='sources'?<Sources/>:modal==='timer'?<SleepTimer/>:
        modal==='file'||modal==='link'?<OpenMedia link={modal==='link'}/>:modal==='clear'?<div className="stack"><p>此操作会移除全部观看记录和续播进度。</p><div className="row modal-actions"><Button onClick={()=>open(null)}>取消</Button><Button kind="primary" onClick={()=>{forget();open(null)}}>清空</Button></div></div>:
        modal==='preview'?<div className="stack"><div className="row"><img alt="" src="./art/airview.png" width="52"/><div><h2>AirView 悦投</h2><div className="muted">{about.edition}</div></div></div><p>{about.description}</p>
          {deck?<UpdatePanel/>:<Button onClick={()=>open(null)}>知道了</Button>}</div>:
        <div className="stack"><Button icon="cast" onClick={()=>open('guide')}>设备连接指南</Button><Button icon="wifi" onClick={()=>open('diagnostics')}>找不到电脑</Button><Button icon="keyboard" onClick={()=>go('settings')}>设置与快捷键</Button><Button icon="info_outline" onClick={()=>open('preview')}>{about.title}</Button></div>}
    </div>
  </dialog>
}

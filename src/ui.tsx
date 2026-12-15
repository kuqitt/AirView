import {createContext, useContext, useState, type ComponentProps, type ReactNode} from 'react'
import {send, useNative} from './native'
import {media, type Page, type Modal, type Mode, type Value, type WindowCommand, type WindowState} from './media'
import type {Deck} from './deck'

export type AirPlayState={
  state:'preview'|'idle'|'starting'|'ready'|'connecting'|'streaming'|'error'|'stopping'
  name:string;message:string;address:string;pin:string;device:string;video:boolean;audio:boolean
  width?:number;height?:number;viewWidth?:number;viewHeight?:number
  mirrorMode?:'smart'|'original'|'fill'|'manual';fullscreen?:boolean;mini?:boolean;privacy?:boolean
  firewall:'checking'|'unknown'|'allowed'|'needed'; firewallMessage:string
}
export type ReceiverAction='start'|'stop'|'restart'|'code'|'show'|'hide'|'layout'|'firewall'
export type AppState = {
  deck:Deck|null
  airplay:AirPlayState;receiver:(action:ReceiverAction)=>void
  page:Page; go:(to:Page)=>void; open:(modal:Modal)=>void; notify:(msg:string)=>void
  prefs:Record<string,Value>; setPref:(key:string,value:Value)=>void
  play:(id:number,mode?:Mode,ep?:number)=>void; current:number; mode:Mode; episode:number
  showDetail:(id:number)=>void; favorites:number[]; star:(id:number)=>void
  recent:number[]; forget:(id?:number)=>void; query:string; search:(q:string)=>void
  win:WindowState; command:(cmd:WindowCommand)=>void; prev:()=>void; leave:()=>void
  paused:boolean; pause:()=>void; position:number; seek:(value:number)=>void; progress:number[]; episodes:number[]
}
export const UI = createContext<AppState | null>(null)
export function useApp(){return useContext(UI)!}

const material = new Set(['pause','skip_next','skip_previous','play_arrow','favorite','star','replay_10','forward_10'])
export function Icon({name,size=18,className=''}:{name:string,size?:number,className?:string}) {
  const src=material.has(name) ? 'icons' : 'lucide'
  return <img alt="" aria-hidden="true" draggable={false} className={`ico ${className} ${src}`} src={`./${src}/${name}.png`} width={size} height={size}/>
}
type ButtonProps=ComponentProps<'button'> & {icon?:string; kind?:'ghost'|'primary'|'soft';size?:number}
export function Button({icon,kind='soft',children,className='',size=17,...rest}:ButtonProps){
  return <button className={`btn ${kind} ${className}`} {...rest}>{icon && <Icon name={icon} size={size}/>}{children}</button>
}
export function AllowLan({service}:{service:'android'|'dlna'}) {
  const [waiting,setWaiting]=useState(false)
  useNative<{action:string}>('lan',event=>{ if(event.action===service)setWaiting(false) })
  return <Button icon="shield-check" disabled={waiting} onClick={()=>{setWaiting(true);send('lan',{action:service})}}>
    {waiting?'正在申请权限':'允许家庭网络'}
  </Button>
}
export function IconButton({label,icon,size=18,className='',...rest}:ButtonProps & {label:string;icon:string}){
  return <button type="button" className={`ibtn ${className}`} title={label} aria-label={label} {...rest}><Icon name={icon} size={size}/></button>
}
export function Toggle({checked,onChange,label}:{checked:boolean,onChange:(v:boolean)=>void,label:string}){
  return <button className="toggle" type="button" role="switch" aria-label={label} aria-checked={checked} onClick={()=>onChange(!checked)}><span/></button>
}
export function Poster({id}:{id:number}){
  const item=media[id]
  return <div className="poster" aria-hidden="true"><div style={{top:`${item.focus}%`,transform:`translateY(-${item.focus}%)`}}><img src="./art/cinema.png" draggable={false} style={{left:`${-(id%4)*100}%`,top:`${-Math.floor(id/4)*100}%`}} alt=""/></div></div>
}
export function PairCode(){return <div className="paircode" title="配对码样式示意，当前不可扫描"><img width="106" height="106" src="./icons/qr_code_2.png" alt="配对码示意"/><span>扫码示意</span></div>}
export function Section({title,children}:{title:string,children?:ReactNode}){return <div className="row section"><h2 className="grow">{title}</h2>{children}</div>}
export function Tabs({items,value,onChange,label}:{items:string[];value:string;onChange:(v:string)=>void;label:string}){
  return <div className="tabs" aria-label={label}>{items.map(item=><button type="button" key={item} onClick={()=>onChange(item)} aria-pressed={value===item}>{item}</button>)}</div>
}
export function Range({label,value,min=0,max=100,step=1,onChange}:{label:string;value:number;min?:number;max?:number;step?:number;onChange:(n:number)=>void}){
  return <input className="range" type="range" aria-label={label} min={min} max={max} value={value} step={step} onChange={e=>onChange(e.target.valueAsNumber)} style={{backgroundSize:`${100*(value-min)/(max-min)}% 4px,100% 4px`}}/>
}

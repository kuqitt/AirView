import {useEffect, useRef, useState} from 'react'
import {send, useNative} from './native'
import {Button, Icon, IconButton, useApp} from './ui'
import './paired-devices.css'

type Device = {name:string; date:string}
type Snapshot = {stamp?:string; stopped:boolean; devices?:Device[]; message?:string; error?:string}

function Removal({device, close, confirm}:{device:Device; close:()=>void; confirm:()=>void}) {
  const ref = useRef<HTMLDialogElement>(null)
  useEffect(()=>{
    const modal = ref.current!
    modal.showModal()
    return ()=>modal.close()
  },[])
  return <dialog className="modal" aria-labelledby="paired-remove-title" ref={ref} onKeyDown={e=>e.stopPropagation()}
    onCancel={e=>{e.preventDefault(); close()}}>
    <div className="dialog-inner stack">
      <h2 id="paired-remove-title">取消此设备的配对？</h2>
      <p className="paired-warning">取消后，「<bdi>{device.name}</bdi>」需重新验证才能使用 AirPlay。手机遥控连接不受影响。</p>
      <div className="row modal-actions"><Button onClick={close}>保留配对</Button><Button kind="primary" onClick={confirm}>确认取消配对</Button></div>
    </div>
  </dialog>
}

export function PairedDevices() {
  const {airplay,notify,prefs} = useApp()
  const [data, update] = useState<Snapshot | null>(null)
  const [choice, choose] = useState<number | null>(null)
  const idle = airplay.state === 'idle' || airplay.state === 'error'
  const devices = data?.devices ?? []
  const stopped = idle && data?.stopped === true
  const sync = ()=>send('paired',{action:'sync'})
  useNative<Snapshot>('paired', value=>{
    choose(null)
    update(value)
    if (value.message) notify(value.message)
  })
  useEffect(()=>{
    choose(null)
    sync()
  },[airplay.state])

  return <section className="paired-devices" aria-label="AirPlay 已配对设备">
    <div className="row avcast-management">
      <h3 className="grow">已配对设备{data?.devices && <span>{devices.length}</span>}</h3>
      <IconButton icon="refresh" size={17} label="刷新配对列表" onClick={sync}/>
    </div>
    <div className="panel avcast-list">
      {!devices.length && <div className="muted row" role="status"><Icon name="devices" size={21}/>
        {data?.error || (!data ? '正在读取配对记录…' : prefs.pairPolicy === '每次连接时验证' ? '每次连接时验证不会保存新的配对记录。' : '通过 AirPlay 首次验证的设备会出现在这里。')}
      </div>}
      {devices.map((device,index)=><div className="row" key={index}>
        <Icon name="smartphone" size={20}/>
        <div className="grow paired-label"><bdi className="ellipsis" title={device.name}>{device.name}</bdi>
          <span className="muted">{device.date ? `配对于 ${device.date}` : '配对日期未知'}</span>
        </div>
        <Button kind="ghost" disabled={!stopped} onClick={()=>choose(index)} aria-label={`取消与${device.name}的配对`}>取消配对</Button>
      </div>)}
    </div>
    {devices.length>0 && !stopped && <p className="muted paired-note">请先停止 AirPlay 接收，再取消配对。</p>}
    {choice !== null && stopped && devices[choice] && <Removal device={devices[choice]} close={()=>choose(null)} confirm={()=>{
      send('paired',{action:'remove',index:choice,stamp:data.stamp})
      choose(null)
    }}/>}
  </section>
}

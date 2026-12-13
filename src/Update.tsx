import {createContext, useContext, useEffect, useRef, useState, type ReactNode} from 'react'
import {send, useNative} from './native'
import {Button, Toggle} from './ui'
import './update.css'

type Update = {
  state:'idle'|'checking'|'current'|'available'|'downloading'|'verifying'|'ready'|'installing'|'error'
  current:string; latest:string; notes:string; size:number; received:number; message:string
  source:string; channel:string; auto:boolean; checked:string; retry:'check'|'download'|'install'
}
const Updates = createContext<Update|null>(null)

export function UpdateProvider({children}:{children:ReactNode}) {
  const [snapshot, setSnapshot] = useState<Update|null>(null)
  useNative<Update>('update', setSnapshot)
  useEffect(()=>send('update',{action:'sync'}),[])
  return <Updates.Provider value={snapshot}>{children}</Updates.Provider>
}

function percent(update:Update) {
  return update.size > 0 ? Math.min(100,Math.floor(100*update.received/update.size)) : 0
}

export function useUpdateBadge() {
  const update = useContext(Updates)
  switch (update?.state) {
    case 'available': return '有新版本'
    case 'downloading': return `下载 ${percent(update)}%`
    case 'verifying': return '校验中'
    case 'ready': return '重启更新'
    case 'error': if (update.retry !== 'check') return '更新失败'
  }
}

function InstallPrompt({version, dismiss}:{version:string; dismiss:()=>void}) {
  const dialog = useRef<HTMLDialogElement>(null)
  useEffect(()=>{
    const el = dialog.current!
    el.showModal()
    return ()=>el.close()
  },[])
  return <dialog className="modal" ref={dialog} aria-label="重启安装更新" onKeyDown={e=>e.stopPropagation()}
      onCancel={e=>{e.preventDefault(); e.stopPropagation(); dismiss()}}>
    <div className="dialog-inner stack">
      <h2>重启悦投并安装 {version}？</h2>
      <p>重启会中断播放、投屏和文件传输。正在传片时，建议传完再安装。</p>
      <div className="modal-actions row">
        <Button onClick={dismiss}>稍后安装</Button>
        <Button kind="primary" icon="rotate-cw" onClick={()=>{dismiss(); send('update',{action:'install'})}}>确认重启</Button>
      </div>
    </div>
  </dialog>
}

function validSource(address:string) {
  try {
    const url = new URL(address)
    if (url.username || url.password || url.hash || /[\s\\]/.test(address)) return false
    return url.protocol==='https:' || (url.protocol==='http:' && ['localhost','127.0.0.1','[::1]'].includes(url.hostname))
  } catch { return false }
}

function UpdateOptions({update, busy}:{update:Update; busy:boolean}) {
  const [editing, edit] = useState(false)
  const [draft, setDraft] = useState(update.source)
  const source = draft.trim()
  const invalid = !!source && !validSource(source)
  const configure = (source:string, auto:boolean)=>send('update',{action:'configure', source, auto})
  function save(url:string) {
    if (!busy) configure(url, update.auto)
    edit(false)
  }
  return <fieldset className="update-options" disabled={busy}>
    <div className="row">
      <span className="grow">启动时自动检查更新</span>
      <Toggle checked={update.auto} label="启动时自动检查更新" onChange={auto=>configure(update.source,auto)} />
    </div>
    <div className="row">
      <div className="grow">更新来源<p className="update-channel" dir="auto">{update.channel || update.source || 'GitHub Releases'}</p></div>
      {!editing && <Button kind="ghost" icon="edit" onClick={()=>{setDraft(update.source);edit(true)}}>更改来源</Button>}
    </div>
    {editing && <form className="update-form" noValidate onSubmit={e=>{
      e.preventDefault()
      if (!invalid && source && source!==update.source) save(source)
    }}>
      <input aria-label="更新清单地址" type="url" autoFocus autoComplete="off" placeholder="https://…/latest.json"
        spellCheck={false} maxLength={2048} value={draft} onChange={e=>setDraft(e.target.value)} aria-invalid={invalid}/>
      {invalid ? <p role="alert">请输入有效的 HTTPS 更新清单地址。</p> : <p>仅接受悦投签名的更新。</p>}
      <div className="row">
        {update.source && <Button type="button" kind="ghost" onClick={()=>save('')}>恢复默认</Button>}
        <div className="grow"/>
        <Button type="button" onClick={()=>edit(false)}>取消</Button>
        <Button type="submit" kind="primary" disabled={!source || invalid || source===update.source}>保存</Button>
      </div>
    </form>}
  </fieldset>
}

function megabytes(bytes:number) {
  return (bytes/1048576).toFixed(1)+' MB'
}

function UpdateStatus({update}:{update:Update}) {
  const {state, latest, message, notes, size, received, checked, retry} = update
  const [confirm, setConfirm] = useState(false)
  const failed = state==='error'
  const downloading = state==='downloading'
  const action = failed ? retry : state==='ready' ? 'install' : state==='available' ? 'download' : 'check'
  const titles = {
    idle:`当前版本 ${update.current}`, checking:'正在检查更新…', current:'已是最新版本',
    available:`发现新版本 ${latest}`, downloading:`正在下载 ${latest}`, verifying:'正在校验更新包…',
    ready:`${latest} 已就绪`, installing:'正在安装更新…',
    error:retry==='install' ? '安装未完成' : retry==='download' ? '下载未完成' : '未能检查更新',
  }
  const showRelease = !!latest && (action!=='check' || downloading || state==='verifying')
  const details = downloading ? `${megabytes(received)} / ${megabytes(size)} · ${percent(update)}%`
    : showRelease && size ? `Windows x64 · ${megabytes(size)}` : checked ? `上次检查：${checked}` : ''
  return <div className="update-status">
    <div className="row">
      <div className="grow">
        <strong role="status" className={failed?'update-error':undefined}>{titles[state]}</strong>
        {details && <p>{details}</p>}
      </div>
      {downloading ? <Button icon="close" onClick={()=>send('update',{action:'cancel'})}>取消下载</Button>
        : action==='install' ? <Button kind="primary" icon="rotate-cw" onClick={()=>setConfirm(true)}>{failed?'重试安装':'重启安装'}</Button>
        : action==='download' ? <Button kind="primary" icon="download" onClick={()=>send('update',{action})}>{failed?'重新下载':'下载更新'}</Button>
        : ['idle','current','error'].includes(state) && <Button icon="refresh" onClick={()=>send('update',{action})}>{failed?'重新检查':'检查更新'}</Button>}
    </div>
    {downloading && <progress aria-label="更新下载进度" max={size || 1} value={received} />}
    {message && message!==titles[state] && <p className="update-message">{message}</p>}
    {showRelease && notes && <div className="update-notes"><b>更新内容</b><p>{notes}</p></div>}
    {confirm && action==='install' && <InstallPrompt version={latest} dismiss={()=>setConfirm(false)} />}
  </div>
}

export function UpdatePanel() {
  const update = useContext(Updates)
  if (!update) return <div className="config-field muted" role="status">正在读取更新设置…</div>
  return <section className="update-panel" aria-label="更新设置">
    <UpdateStatus key={update.state} update={update}/>
    <UpdateOptions key={update.source} update={update} busy={['checking','downloading','verifying','installing'].includes(update.state)}/>
  </section>
}

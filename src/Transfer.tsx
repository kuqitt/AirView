import { useEffect, useRef, useState } from 'react'
import { useApp, Icon, Button, IconButton, Toggle, PairCode, Poster } from './ui'
import { media } from './media'
import './transfer.css'

type Direction = 'phone' | 'computer'
type Job = {
  key: number
  id: number
  from: Direction
  state: 'running' | 'paused' | 'failed' | 'done'
  progress: number
}

const samples: Job[] = [
  { key: 1, id: 1, from: 'phone', state: 'running', progress: 36 },
  { key: 2, id: 5, from: 'computer', state: 'paused', progress: 72 },
  { key: 3, id: 2, from: 'phone', state: 'done', progress: 100 },
  { key: 4, id: 8, from: 'phone', state: 'failed', progress: 18 },
]
const sizes = [2150, 1610, 840, 298, 786, 2420, 2150, 480, 670, 206, 630, 349]
const filename = (id: number) => `${media[id].title}.${id % 3 === 1 ? 'mov' : 'mp4'}`
const size = (id: number) => sizes[id] < 1024 ? `${sizes[id]} MB` : `${(sizes[id] / 1024).toFixed(2)} GB`

function Picker({ from, code, back, send }: {
  from: Direction; code: string; back: () => void; send: (ids: number[]) => void
}) {
  const { prefs } = useApp()
  const phone = from === 'phone'
  const options = phone ? [3, 8, 9, 11, 1, 7] : [0, 4, 2, 5, 10, 6]
  const [selected, setSelected] = useState(options.slice(0, 1))
  return <section className="panel avsend-picker">
    <div className="row">
      <IconButton icon="arrow_back" label="返回文件传输" onClick={back} />
      <h3 className="grow">{phone ? '手机网页预览' : '选择电脑上的视频'}</h3>
      <span className="avsend-caption">{phone ? 'iPhone 相册' : '电脑视频库'} · 示例</span>
    </div>
    <div className="avsend-peer row">
      <Icon name={phone ? 'desktop_windows' : 'phone_iphone'} size={20} />
      <div className="grow avsend-ellip">接收设备：{phone ? String(prefs.name) : '我的 iPhone'}</div>
      <span>配对码 {code}</span>
    </div>
    <div className="avsend-grid">
      {options.map(id => <button key={id} aria-pressed={selected.includes(id)} onClick={() =>
        setSelected(old => old.includes(id) ? old.filter(v => v !== id) : [...old, id])}>
        <div className="avsend-photo"><Poster id={id} />{selected.includes(id) && <span><Icon name="check" size={14} /></span>}</div>
        <div className="avsend-ellip">{media[id].title}</div>
        <small>{size(id)}</small>
      </button>)}
    </div>
    <div className="row avsend-actions">
      <button className="avsend-link" onClick={() => setSelected(selected.length === options.length ? [] : options)}>
        {selected.length === options.length ? '取消全选' : '全选'}</button>
      <span className="avsend-caption grow">仅演示，不会发送文件</span>
      <Button kind="primary" icon="send" onClick={() => send(selected)}>发送到{phone ? '电脑' : '手机'}（{selected.length}）</Button>
    </div>
  </section>
}

function JobRow({ job, update, remove }: { job: Job; update: (state: Job['state']) => void; remove: () => void }) {
  const { play } = useApp()
  const { state, progress, from, id } = job
  const action = { paused: '继续传输', failed: '重试', running: '暂停传输', done: '预览播放' }[state]
  const icon = { paused: 'play_arrow', failed: 'refresh', running: 'pause', done: 'play_circle_outline' }[state]
  return <div className="avsend-job">
    <div className="avsend-thumb"><Poster id={id} /></div>
    <div className="avsend-title">
      <div className="avsend-ellip" title={filename(id)}>{filename(id)}</div>
      <p>{size(id)}<span> · </span>{from === 'phone' ? '来自 iPhone' : '发往 iPhone'}</p>
    </div>
    <div className={`avsend-status avsend-${state}`}>
      {state === 'done' ? <span>已完成</span> : state === 'failed' ? <span>传输失败 · 连接中断</span> : <>
        <div>{state === 'running' ? `${Math.ceil(sizes[id] / 100)} MB/s` : '已暂停'}<span>{progress}%</span></div>
        <progress value={progress} max={100} aria-label={filename(id)} />
      </>}
    </div>
    <div className="row avsend-job-buttons">
      <IconButton label={action} icon={icon} onClick={() => state === 'done' ? play(id, 'local') : update(state === 'running' ? 'paused' : 'running')} />
      <IconButton label="移出传输列表" icon="close" onClick={remove} />
    </div>
  </div>
}

export default function Transfer() {
  const { notify, open } = useApp()
  const [code, setCode] = useState('218 406')
  const [from, setFrom] = useState<Direction | null>(null)
  const [jobs, setJobs] = useState(samples)
  const next = useRef(samples.length)
  const running = jobs.some(j => j.state === 'running')
  const active = jobs.filter(j => j.state === 'running' || j.state === 'paused')
  const done = jobs.filter(j => j.state === 'done')

  useEffect(() => {
    if (!running) return
    const tick = window.setInterval(() => setJobs(old => old.map((job): Job => {
      if (job.state !== 'running') return job
      const progress = job.progress + 1
      return { ...job, progress, state: progress === 100 ? 'done' : 'running' }
    })), 1000)
    return () => window.clearInterval(tick)
  }, [running])

  function send(ids: number[]) {
    if (!from || !ids.length) return notify('请先选择要发送的视频')
    const added = ids.map((id): Job => ({ id, key: ++next.current, progress: 0, from, state: 'running' }))
    setJobs(old => [...added, ...old])
    setFrom(null)
    notify(`${added.length} 个示例视频已加入传输列表`)
  }

  return <div className="avsend-root">
    {from ? <Picker from={from} code={code} back={() => setFrom(null)} send={send} /> :
      <div className="avsend-intro">
        <section className="panel avsend-receive">
          <div className="avsend-qr"><PairCode /></div>
          <div>
            <h3>从手机接收</h3>
            <p>手机与电脑连接同一路由器后扫码</p>
            <div className="row avsend-code"><span>临时码</span><strong>{code}</strong>
              <IconButton icon="refresh" label="刷新临时码" onClick={() => {
                const value = String(Math.floor(Math.random() * 900000 + 100000))
                setCode(`${value.slice(0, 3)} ${value.slice(3)}`)
                notify('已刷新演示配对码')
              }} />
            </div>
            <Button icon="phone_iphone" onClick={() => setFrom('phone')}>预览手机网页</Button>
          </div>
        </section>
        <section className="panel avsend-outgoing">
          <div>
            <h3>发送到手机</h3>
            <p>从电脑选择视频，支持批量发送</p>
            <Button kind="primary" icon="send" onClick={() => setFrom('computer')}>选择视频</Button>
          </div>
          <div className="avsend-covers" aria-hidden="true">
            {[8, 9, 3].map(id => <div key={id}><Poster id={id} /></div>)}
          </div>
        </section>
      </div>}
    <div className="avsend-summary row">
      <h3>传输列表</h3><span className="avsend-caption grow">{active.length} 个待完成 · {done.length} 个已完成</span>
      {active.length > 0 && <button className="avsend-link" onClick={() => setJobs(old => old.map(job =>
        job.state === (running ? 'running' : 'paused') ? { ...job, state: running ? 'paused' : 'running' } : job))}>
        {running ? '全部暂停' : '全部继续'}</button>}
      {done.length > 0 && <button className="avsend-link" onClick={() => setJobs(old => old.filter(j => j.state !== 'done'))}>清除已完成</button>}
    </div>
    <section className="panel avsend-queue" aria-label="传输列表">
      {jobs.length ? jobs.map(job => <JobRow key={job.key} job={job}
        update={state => setJobs(old => old.map(j => j.key === job.key ? { ...j, state } : j))}
        remove={() => setJobs(old => old.filter(j => j.key !== job.key))} />) :
        <div className="avsend-empty">列表为空，请选择视频开始传输</div>}
    </section>
    <div className="avsend-foot row">
      <span className="grow">界面预览 · 配对码和传输任务均为示例</span>
      <button className="avsend-link" onClick={() => open('sources')}><Icon name="folder_open" size={16} />媒体来源</button>
    </div>
  </div>
}

const locations = [
  { key: 'movies', name: '本地电影', path: 'D:\\影音\\电影', icon: 'folder', enabled: true },
  { key: 'inbox', name: '手机传片', path: 'D:\\影音\\AirView', icon: 'phone_iphone', enabled: true },
  { key: 'nas', name: '家庭 NAS', path: 'smb://HomeNAS/Media', icon: 'server', enabled: true },
  { key: 'backup', name: '家庭相册', path: 'smb://HomeNAS/Photos', icon: 'server', enabled: false },
]

export function Sources() {
  const { prefs, setPref, go, notify } = useApp()
  const [adding, setAdding] = useState<'local' | 'nas' | null>(null)
  const [index, setIndex] = useState(0)
  const nas = adding === 'nas'
  const source = locations[index]
  return <div className="stack avsend-modal">
    <p className="avsend-caption">仅预览示例目录，不会扫描电脑或连接 NAS。</p>
    {adding ? <>
      <div className="row">
        <IconButton icon="arrow_back" label="返回来源列表" onClick={() => setAdding(null)} />
        <strong>{nas ? '添加 NAS 共享' : '添加本地目录'}</strong>
      </div>
      {nas && <label className="avsend-field">连接方式<select aria-label="连接方式"><option>SMB 3.0</option><option>SMB 2.0</option></select></label>}
      <label className="avsend-field">{nas ? '共享目录' : '文件夹'}
        <select value={index} onChange={e => setIndex(Number(e.target.value))}>
          {locations.map((item, i) => (item.icon === 'server') === nas && <option key={item.key} value={i}>{item.path}</option>)}
        </select>
      </label>
      <div className="row avsend-actions"><Button kind="ghost" onClick={() => setAdding(null)}>取消</Button>
        <Button kind="primary" icon="check" onClick={() => {
          setPref(`source.${source.key}`, true)
          notify(`已在预览中启用「${source.name}」`)
          setAdding(null)
        }}>启用此目录</Button>
      </div>
    </> : <>
      <div>{locations.map(item => <div key={item.key} className="row avsend-location">
        <Icon name={item.icon} size={21} />
        <div className="grow">{item.name}<p>{item.path}</p></div>
        <Toggle label={item.name} checked={Boolean(prefs[`source.${item.key}`] ?? item.enabled)}
          onChange={enabled => setPref(`source.${item.key}`, enabled)} />
      </div>)}</div>
      <div className="row avsend-actions">
        <Button icon="folder_open" onClick={() => { setAdding('local'); setIndex(0) }}>本地目录</Button>
        <Button icon="server" onClick={() => { setAdding('nas'); setIndex(3) }}>添加 NAS</Button>
        <div className="grow" /><Button kind="primary" onClick={() => go('library')}>查看影音库</Button>
      </div>
    </>}
  </div>
}

export function OpenMedia({ link }: { link: boolean }) {
  const { open, go, play, notify } = useApp()
  const [url, setUrl] = useState('')
  const [names, setNames] = useState<string[]>([])
  const picker = useRef<HTMLInputElement>(null)
  const choose = (files: FileList | null) => {
    if (files?.length) setNames(Array.from(files, file => file.name))
  }
  function previewLink() {
    try {
      const address = new URL(url.trim())
      if (!['https:', 'http:'].includes(address.protocol)) throw Error()
    } catch {
      return notify('请输入有效的 http 或 https 链接')
    }
    play(5, 'cast')
  }

  return <div className="stack avsend-modal">
    {link ? <>
      <label className="avsend-field">视频或网页链接
        <input type="url" value={url} onChange={event => setUrl(event.target.value)} placeholder="https://…" autoFocus
          onKeyDown={event => { if (event.key === 'Enter' && !event.nativeEvent.isComposing) previewLink() }} />
      </label>
      <p className="avsend-caption">仅检查链接格式，预览时使用示例视频，不会访问该地址。</p>
      <div className="row avsend-actions">
        <button className="avsend-link" onClick={() => setUrl('https://example.com/ocean.mp4')}>填入示例链接</button>
        <div className="grow" /><Button kind="primary" icon="play_arrow" onClick={previewLink}>预览播放</Button>
      </div>
    </> : <>
      <input type="file" multiple hidden ref={picker} accept="video/*,.mkv,.mov,.avi" onChange={e => {
        choose(e.target.files)
        e.target.value = ''
      }} />
      <button className="avsend-drop" onClick={() => picker.current?.click()}
        onDragOver={event => event.preventDefault()} onDrop={event => {
          event.preventDefault()
          choose(event.dataTransfer.files)
        }}>
        <Icon name="drive_folder_upload" size={32} />
        <strong>选择视频或拖到这里</strong>
        <span>仅预览文件名，不会读取或上传视频</span>
      </button>
      {names.length > 0 && <div>
        <div className="row"><strong className="grow">已选择 {names.length} 个文件</strong>
          <button className="avsend-link" onClick={() => setNames([])}>清空</button>
        </div>
        <div className="avsend-names">{names.map((name, i) => <div key={i} title={name} className="avsend-ellip">{name}</div>)}</div>
      </div>}
      <div className="row avsend-example">
        <div className="avsend-thumb"><Poster id={2} /></div>
        <div className="grow avsend-ellip">{filename(2)}<p>示例文件 · {size(2)}</p></div>
        <Button icon="play_arrow" onClick={() => play(2, 'local')}>播放示例</Button>
      </div>
    </>}
    <div className="row avsend-alternate">
      <button className="avsend-link" onClick={() => open(link ? 'file' : 'link')}><Icon name={link ? 'folder_open' : 'link'} size={16} />{link ? '打开文件' : '打开链接'}</button>
      <button className="avsend-link" onClick={() => go('transfer')}><Icon name="phone_iphone" size={16} />从手机接收</button>
    </div>
  </div>
}

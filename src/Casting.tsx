import { useEffect, useState } from 'react'
import { Button, Icon, IconButton, Toggle, useApp } from './ui'
import { AirPlayDiagnostics, AirPlayHint, AirPlaySession, useAirPlayStatus } from './AirPlayStatus'
import { DlnaPanel, useDlna } from './Dlna'
import { send } from './native'
import './casting.css'
import {PairedDevices} from './PairedDevices'

const devices = ['iPhone 15 Pro', '小米 14', 'iPad Air']
const methods = [
  {
    name: 'iPhone / iPad', icon: 'filter_none', channel: 'airplay', protocol: 'AirPlay', device: 0,
    title: '屏幕镜像', step: '下拉控制中心，轻点「屏幕镜像」', action: '镜像', mode: 'mirror',
    hint: '手机和电脑同步显示。锁屏会中断镜像，消息通知也可能出现在大屏上。',
  },
  {
    name: '视频投放', icon: 'cast', channel: 'dlna', protocol: 'DLNA', device: 0,
    title: 'App 内投放', step: '打开视频，轻点播放器中的 TV 投屏按钮', action: '播放', mode: 'cast',
    hint: '能否锁屏续播取决于视频平台和节目。部分会员内容需要使用官方电脑端播放。',
  },
  {
    name: 'Android', icon: 'smartphone', channel: 'androidCast', protocol: '安卓镜像', device: 1,
    title: '安卓屏幕镜像', step: '下拉快捷设置，选择「无线投屏」', action: '镜像', mode: 'mirror',
    hint: '不同品牌的投屏入口和支持的协议可能不同，也可以在系统设置中搜索「投屏」。',
  },
  {
    name: '音频', icon: 'audio-lines', channel: 'airplay', protocol: 'AirPlay', device: 2,
    title: '音频播放', step: '从控制中心打开音乐面板，轻点「隔空播放」', action: '试听', mode: 'audio',
    hint: '只传输声音，手机画面不显示在电脑上。要切回手机，在音频输出中重新选择本机。',
  },
] as const

type Stage = 'waiting' | 'request' | 'declined' | 'linked' | 'offline' | 'retrying'
type Method = typeof methods[number]
const pairKey = (device: number) => `cast.paired.${device}`
const paired = (prefs: Record<string, string | boolean | number>, device: number) => Boolean(prefs[pairKey(device)] ?? (device === 2))

function Methods({ current, choose }: { current: number; choose: (value: number) => void }) {
  return <div className="avcast-methods" role="group" aria-label="投屏方式">
    {methods.map((choice, index) => <button key={choice.name} aria-pressed={index === current}
      onClick={() => choose(index)}><Icon name={choice.icon} size={19} />{choice.name}</button>)}
  </div>
}

function Instructions({ method }: { method: Method }) {
  const { prefs, deck } = useApp()
  const { name, preview } = useAirPlayStatus()
  const dlna = useDlna()
  const live = !preview && method.channel === 'airplay'
  if (!preview && method.channel === 'androidCast') return <ol className="avcast-steps">
    <li>在 Windows「投影到此电脑」中开启无线显示</li>
    <li>{method.step}</li>
    <li>选择 <strong>{deck?.system.computer || '此电脑'}</strong>，在电脑上允许连接</li>
  </ol>
  return <ol className="avcast-steps">
    <li>{preview ? '手机连接家中路由器的主 Wi-Fi' : '手机连接与电脑同一路由器的主 Wi-Fi'}</li>
    <li>{method.step}</li>
    <li>选择设备 <strong>{live ? name : dlna.name || prefs.name}</strong></li>
    {!preview && method.channel === 'dlna' && <li>在电脑上确认片源后播放</li>}
    {live && <li>{prefs.pairPolicy === '仅允许已配对设备'
      ? '仅允许已配对的设备。首次使用请到「设置 → 投屏与隐私」将连接验证改为「首次连接时验证」。'
      : `${prefs.pairPolicy === '每次连接时验证' ? '每次' : '首次'}连接时，手机若提示输入「AirPlay 密码」，请填写电脑显示的四位验证码`}</li>}
  </ol>
}

function Hint({ method }: { method: Method }) {
  const { prefs, deck } = useApp()
  const focus = deck && method === methods[0] && prefs.hideNotifications !== false
  return <p className="avcast-note">{focus ? '镜像时通知也会显示在电脑上。建议先在 iPhone 控制中心开启「专注模式」。'
    : deck && method.channel === 'androidCast' ? 'Miracast 需要手机、电脑无线网卡和显卡驱动支持。仅插网线时，可改用视频投放或扫码传片。'
      : method.hint}</p>
}

export function Guide() {
  const { go, open, prefs, setPref, page } = useApp()
  const { preview, active, busy, pin } = useAirPlayStatus()
  const dlna = useDlna()
  const [tab, setTab] = useState(!preview && page !== 'cast' ? 0 : Number(prefs.castMethod ?? 0))
  const method = methods[tab]
  return <div className="avcast-dialog stack">
    <Methods current={tab} choose={setTab} />
    {!preview && ((method.channel === 'airplay' && !active && !busy) || (tab === 1 && !dlna.active)) &&
      <p className="avcast-note">先在电脑的「无线投屏」页开启接收。</p>}
    <Instructions method={method} />
    {method.channel === 'airplay' && pin && <PairingPin pin={pin} />}
    <Hint method={method} />
    <div className="avcast-end row">
      <Button icon="wifi" kind="ghost" onClick={() => open('diagnostics')}>连接诊断</Button>
      <Button kind="primary" onClick={() => { setPref('castMethod', tab); go('cast') }}>前往无线投屏</Button>
    </div>
  </div>
}

export function Diagnostics() {
  const { airplay } = useApp()
  return airplay.state === 'preview' ? <PreviewDiagnostics /> : <AirPlayDiagnostics />
}

function PairingPin({ pin }: { pin: string }) {
  return <div className="avcast-pin row" role="status"><span>在手机上输入验证码</span><strong>{pin}</strong></div>
}

function PreviewDiagnostics() {
  const { prefs, setPref, open } = useApp()
  const checks = [
    ['discovery', '局域网可见性'], ['airplay', 'AirPlay 镜像与音频'],
    ['dlna', 'DLNA 视频投放'], ['androidCast', '安卓屏幕镜像'],
  ]
  const [done, mark] = useState(false)
  const [network, confirm] = useState(false)
  const [permission, grant] = useState(false)
  return <div className="avcast-dialog stack">
    <p className="avcast-note">预览版只检查本机接收设置。网络和权限需要手动确认。</p>
    <div className="avcast-checks">
      {checks.map(([key, label]) => <div className="row" key={key}>
        <span className="grow">{label}</span>
        <Toggle label={label} checked={prefs[key] !== false} onChange={value => setPref(key, value)} />
      </div>)}
    </div>
    <div className="avcast-checks">
      <label><input type="checkbox" checked={network} onChange={e => confirm(e.target.checked)} />手机连主 Wi-Fi，电脑网线接入同一路由器</label>
      <label><input type="checkbox" checked={permission} onChange={e => grant(e.target.checked)} />手机已允许 App 访问本地网络</label>
    </div>
    {done && <p className="avcast-note" role="status">{prefs.discovery === false ? '先打开局域网可见性，手机才能发现这台电脑。' :
      !checks.slice(1).some(([key]) => prefs[key] !== false) ? '请至少开启一种接收方式。' :
      !network ? '请检查手机是否连入了访客网络，以及路由器是否开启了设备隔离。' :
      !permission ? '在 iPhone 的「设置 · 隐私与安全性 · 本地网络」中检查对应视频 App 的权限。' :
      '已完成手动检查。仍找不到设备时，请检查接收程序在家庭网络中的防火墙权限。'}</p>}
    <div className="avcast-end row">
      <Button kind="ghost" onClick={() => open('guide')}>连接指南</Button>
      <Button kind="primary" onClick={() => done ? open(null) : mark(true)}>{done ? '完成' : '查看检查建议'}</Button>
    </div>
  </div>
}

function Session({ method }: { method: Method }) {
  const { prefs, setPref, play, open } = useApp()
  const [stage, change] = useState<Stage>('waiting')
  const { device, protocol, mode, channel } = method
  const source = devices[device]
  const disabled = prefs.discovery === false || prefs[channel] === false
  const trusted = paired(prefs, device)
  const restricted = prefs.pairPolicy === '仅允许已配对设备' && !trusted
  useEffect(() => {
    if (disabled || restricted || (!trusted && ['linked', 'retrying', 'offline'].includes(stage))) change('waiting')
    else if (stage === 'retrying') {
      const timer = setTimeout(() => change('linked'), 1250)
      return () => clearTimeout(timer)
    }
  }, [stage, disabled, restricted, trusted])

  function request() {
    change(trusted && prefs.pairPolicy !== '每次连接时验证' ? 'linked' : 'request')
  }
  const title = {
    waiting: '等待设备连接', request: '收到连接请求', declined: '已拒绝请求',
    linked: '已连接', offline: '连接中断', retrying: '正在重新连接',
  }[stage]
  const status = disabled ? '接收已暂停' : restricted ? '设备未配对' : title
  const icon = disabled || restricted ? 'lock' : {
    waiting: 'radio', request: 'shield', declined: 'link_off', linked: 'circle-check',
    offline: 'wifi-off', retrying: 'sync',
  }[stage]
  const message = disabled ? '当前接收方式已关闭。' : restricted ? `请先在设备管理中配对 ${source}。` : {
    waiting: `${protocol} · ${source}`, request: `允许 ${source} 向这台电脑投屏吗？`,
    declined: `已拒绝来自 ${source} 的连接。`, linked: `${source} · ${method.title}`,
    offline: `${source} 暂时离线，请确认手机网络。`, retrying: `正在查找 ${source}…`,
  }[stage]
  return <section className="avcast-session" aria-label="连接演示">
    <div className="avcast-status grow" role="status">
      <div className="row"><span className={'avcast-signal avcast-' + (disabled || restricted ? 'off' : stage)}><Icon name={icon} size={20} /></span>
        <strong>{status}</strong><small>演示</small>
      </div>
      <p>{message}</p>
    </div>
    <div className="avcast-actions row">
      {disabled ? <Button kind="primary" onClick={() => {
        if (prefs.discovery === false) setPref('discovery', true)
        setPref(channel, true)
      }}>开启接收</Button> : restricted ? <Button onClick={() => setPref(pairKey(device), true)}>配对设备</Button> : <>
        {stage === 'waiting' && <Button kind="primary" icon="cast" onClick={request}>模拟连接</Button>}
        {stage === 'request' && <>
          <Button onClick={() => change('declined')}>拒绝</Button>
          <Button kind="primary" icon="check" onClick={() => {
            setPref(pairKey(device), true)
            change('linked')
          }}>允许连接</Button>
        </>}
        {stage === 'declined' && <Button icon="refresh" onClick={request}>重新请求</Button>}
        {stage === 'linked' && <>
          <Button kind="ghost" onClick={() => change('offline')}>模拟掉线</Button>
          <Button kind="primary" icon="play_arrow" onClick={() => play(mode === 'audio' ? 9 : 2, mode)}>预览{method.action}</Button>
        </>}
        {stage === 'offline' && <>
          <Button kind="ghost" onClick={() => open('diagnostics')}>连接诊断</Button>
          <Button kind="primary" icon="refresh" onClick={() => change('retrying')}>重新连接</Button>
        </>}
        {stage === 'retrying' && <Button onClick={() => change('waiting')}>取消重连</Button>}
        {['linked', 'offline', 'declined'].includes(stage) && <IconButton icon="close" label="结束演示" onClick={() => change('waiting')} />}
      </>}
    </div>
  </section>
}

function Devices() {
  const { prefs, setPref, notify } = useApp()
  const [manage, show] = useState(false)
  const count = devices.filter((_, index) => paired(prefs, index)).length
  const policy = String(prefs.pairPolicy ?? '首次连接时验证')
  return <section className="avcast-devices">
    <div className="row avcast-management">
      <h3 className="grow">{manage ? '设备管理' : '已配对设备'} <span>{count}</span></h3>
      <Button kind="ghost" icon={manage ? 'check' : 'settings'} onClick={() => show(!manage)}>{manage ? '完成' : '管理设备'}</Button>
    </div>
    <div className="panel avcast-list">
      {manage && <div className="row">
        <Icon name="shield-check" size={20} />
        <label className="grow" htmlFor="avcast-policy">连接验证</label>
        <select id="avcast-policy" value={policy} onChange={event => setPref('pairPolicy', event.target.value)}>
          <option>首次连接时验证</option><option>每次连接时验证</option><option>仅允许已配对设备</option>
        </select>
      </div>}
      {!manage && count === 0 && <div className="muted row"><Icon name="devices" size={22} />允许连接后，已配对的设备会出现在这里。</div>}
      {devices.map((device, index) => {
        const known = paired(prefs, index)
        if (!known && !manage) return null
        return <div className="row" key={device}>
          <Icon name={index === 2 ? 'devices' : 'smartphone'} size={21} />
          <div className="grow">{device}</div>
          <span className="muted">{known ? '已配对' : '未配对'}</span>
          {manage && <Button kind="ghost" onClick={() => {
            setPref(pairKey(index), !known)
            notify(known ? `已取消与 ${device} 的配对` : `已配对 ${device}`)
          }}>{known ? '取消配对' : '配对'}</Button>}
        </div>
      })}
    </div>
  </section>
}

function WindowsProjection() {
  return <section className="avcast-session avcast-live" aria-label="Windows 无线显示">
    <div className="avcast-status grow">
      <div className="row"><span className="avcast-signal"><Icon name="monitor-smartphone" size={20} /></span><strong>使用 Windows 无线显示</strong></div>
      <p>若未安装，请在系统「可选功能」中添加「无线显示器」。</p>
    </div>
    <Button kind="primary" icon="open_in_new" onClick={() => send('system', { action: 'android' })}>打开投影设置</Button>
  </section>
}

function WiredChoices() {
  const { go, setPref } = useApp()
  return <div className="avcast-wired row">
    <span className="row"><Icon name="settings_ethernet" size={20} />电脑通过网线连接路由器</span>
    <Button icon="cast" onClick={() => setPref('castMethod', 1)}>视频投放</Button>
    <Button icon="qr-code" onClick={() => go('transfer')}>扫码传片</Button>
  </div>
}

export default function Casting() {
  const { prefs, setPref, open, deck } = useApp()
  const { name, active, busy, preview, pin, title } = useAirPlayStatus()
  const dlna = useDlna()
  const tab = Number(prefs.castMethod ?? 0)
  const method = methods[tab]
  const live = !preview && method.channel === 'airplay'
  const android = !preview && tab === 2
  const caption = live ? name : android ? deck?.system.computer || '此电脑' : dlna.name || String(prefs.name)
  return <div className="avcast-root">
    <Methods current={tab} choose={index => setPref('castMethod', index)} />
    {!live && (active || busy) && <button className="avcast-running row" onClick={() => setPref('castMethod', 0)}>
      <Icon name="airplay" /><span className="ellipsis">AirPlay {title} · {name}</span>
      返回接收页<Icon name="chevron_right" size={16} />
    </button>}
    {tab !== 1 && dlna.active && <button className="avcast-running row" onClick={() => setPref('castMethod', 1)}>
      <Icon name="cast" /><span className="ellipsis">DLNA {dlna.current ? '已连接' : '等待投放'} · {dlna.name}</span>
      返回接收页<Icon name="chevron_right" size={16} />
    </button>}
    <div className="panel avcast-panel">
      <div className="avcast-content">
        <div className="avcast-visual">
          <img src="./art/cast-device.png" alt="手机与电脑同步显示海上日落" />
          <div className="avcast-caption row">
            <span>{android ? 'Windows 名称' : '本机名称'}</span><strong title={caption}>{caption}</strong>
            {!android && <IconButton icon="edit" label="编辑设备名称" onClick={() => open('rename')} />}
          </div>
        </div>
        <section className="avcast-guide">
          <div className="row"><h2 className="grow">{method.title}</h2>
            {!android && <button className="avcast-help" onClick={() => open('diagnostics')}><Icon name="circle-help" size={16} />找不到设备</button>}
          </div>
          <Instructions method={method} />
          {live && pin ? <PairingPin pin={pin} /> : <Hint method={method} />}
        </section>
      </div>
      {preview ? <Session key={tab} method={method} /> : live ? <AirPlaySession /> : android ? <WindowsProjection /> : <DlnaPanel />}
    </div>
    {preview ? <Devices /> : live ? <><AirPlayHint /><PairedDevices/></> : android && <WiredChoices />}
  </div>
}

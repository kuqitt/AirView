import { useEffect, useRef, useState } from 'react'
import { clock, media } from './media'
import { Button, Icon, IconButton, PairCode, Poster, Range, Toggle, useApp } from './ui'
import './remote.css'

const sheetTitles = { audio: '声音输出', speed: '播放速度', queue: '播放列表', sleep: '让电脑休眠？' }
type Sheet = keyof typeof sheetTitles

const timerOptions = ['关闭', '15 分钟', '30 分钟', '60 分钟', '本集结束', '再播两集']

export function SleepTimer() {
  const { prefs, setPref, open, notify, current, position } = useApp()
  const timer = String(prefs.timer ?? '关闭')
  const [choice, setChoice] = useState(timerOptions.includes(timer) ? timer : '自定义')
  const [minutes, setMinutes] = useState(choice === '自定义' ? String(parseInt(timer)) : '45')
  const [action, setAction] = useState(String(prefs.sleepAction ?? '停止播放'))
  const [fade, setFade] = useState(Boolean(prefs.fadeOut ?? true))
  const custom = choice === '自定义'
  const invalid = custom && (!Number.isInteger(Number(minutes)) || Number(minutes) < 1 || Number(minutes) > 480)
  const value = custom ? `${Number(minutes)} 分钟` : choice
  const remaining = Math.max(0, media[current].length - position)
  const endsIn = value === '本集结束' ? Math.ceil(remaining / (Number(prefs.speed ?? 1) * 60)) : parseInt(value)
  function apply() {
    if (invalid) return
    setPref('timer', value)
    setPref('sleepAction', action)
    setPref('fadeOut', fade)
    open(null)
    notify(value === '关闭' ? '晚安定时已关闭' : `定时预览：${value} · ${action}`)
  }
  return <div className="remote-timer">
    <div className="remote-sleep-line"><span>结束时间</span>
      <span className="remote-estimate">{invalid ? '请输入 1 至 480 分钟' : value === '关闭' ? '不定时' : value === '再播两集' ? '播放两集后结束' : `约 ${endsIn} 分钟后结束`}</span>
    </div>
    <div className="remote-options" role="group" aria-label="结束时间">
      {timerOptions.map(label => <button key={label} aria-pressed={label === choice} onClick={() => setChoice(label)}>{label}</button>)}
    </div>
    <div className="remote-sleep-line remote-custom">
      <label htmlFor="remote-minutes">自定义时长</label>
      <div><input id="remote-minutes" aria-invalid={invalid} type="number" min={1} max={480} step={1} inputMode="numeric"
        value={minutes} onFocus={() => setChoice('自定义')} onClick={() => setChoice('自定义')}
        onChange={event => { setChoice('自定义'); setMinutes(event.target.value) }}
        onKeyDown={event => { if (event.key === 'Enter') apply() }} /> 分钟</div>
    </div>
    <div className="remote-sleep-line">
      <label htmlFor="remote-action">定时结束后</label>
      <select id="remote-action" value={action} onChange={event => setAction(event.target.value)}>
        {['停止播放', '断开投屏', '关闭显示器', '电脑休眠'].map(label => <option key={label}>{label}</option>)}
      </select>
    </div>
    <div className="remote-sleep-line">
      <span>最后 5 分钟逐渐降低音量</span>
      <Toggle label="音量淡出" checked={fade} onChange={setFade} />
    </div>
    <p><Icon name="info_outline" size={15} />仅预览设置，不会实际关闭显示器或让电脑休眠。</p>
    <div className="remote-sleep-buttons"><Button kind="ghost" onClick={() => open(null)}>取消</Button>
      <Button kind="primary" disabled={invalid} onClick={apply}>保存设置</Button>
    </div>
  </div>
}

function RemoteControls({ standalone }: { standalone: boolean }) {
  const { prefs, setPref, current, episode, play, mode, position, seek, paused, pause, notify, open, go, favorites, star } = useApp()
  const [sheet, setSheet] = useState<Sheet | null>(null)
  const [restoreVolume, setRestoreVolume] = useState(60)
  const modal = useRef<HTMLDivElement>(null)
  const item = media[current]
  const volume = Number(prefs.volume ?? 60)
  const speed = Number(prefs.speed ?? 1)
  const audio = String(prefs.audio ?? '系统默认')
  const timer = String(prefs.timer ?? '关闭')
  const hasTimer = timer !== '关闭'
  const favorite = favorites.includes(current)
  const live = item.type === '直播'
  const ep = Math.min(Math.max(episode, 1), item.episodes ?? 1)
  const [listMode, showEpisodes] = useState(false)

  useEffect(() => {
    if (!sheet) return
    const previous = document.activeElement as HTMLElement | null
    const close = (event: KeyboardEvent) => {
      if (event.key !== 'Escape') return
      event.stopPropagation()
      setSheet(null)
    }
    modal.current?.focus({ preventScroll: true })
    window.addEventListener('keydown', close, true)
    return () => {
      window.removeEventListener('keydown', close, true)
      previous?.focus({ preventScroll: true })
    }
  }, [sheet])

  function jump(delta: number) {
    seek(Math.max(0, Math.min(item.length, position + delta)))
  }
  function switchItem(delta: number) {
    if (item.episodes && ep + delta >= 1 && ep + delta <= item.episodes) {
      play(current, mode, ep + delta)
    } else {
      const next = media[(current + delta + media.length) % media.length]
      play(next.id, next.type === '直播' ? 'live' : 'local', 1)
    }
  }
  function choose(key: string, value: number | string) {
    setPref(key, value)
    setSheet(null)
  }

  return <div className="remote-device">
    <div className="remote-face" inert={Boolean(sheet)}>
      <div className="remote-head">
        {standalone ? <IconButton icon="arrow_back" label="返回手机遥控" onClick={() => go('remote')} />
          : <IconButton icon="open_in_new" label="打开独立遥控器" onClick={() => go('phone')} />}
        <div><strong>{String(prefs.name)}</strong><small>遥控预览</small></div>
        <IconButton icon="bedtime" label="电脑休眠" onClick={() => setSheet('sleep')} size={20} />
      </div>
      <div className="remote-art"><Poster id={current} /></div>
      <div className="remote-info">
        <div><h3>{item.title}</h3><small>{item.episodes ? `第 ${ep} 集 · ` : ''}{item.type} · {item.origin}</small></div>
        <IconButton label={favorite ? '取消收藏' : '收藏'} icon={favorite ? 'favorite' : 'favorite_border'}
          className={favorite ? 'remote-accent' : ''} onClick={() => star(current)} size={22} />
      </div>
      <div className="remote-progress">
        {live ? <small>直播中</small> : <>
          <Range label="播放进度" max={item.length} value={position} onChange={seek} />
          <div><span>{clock(position)}</span><span>{clock(item.length)}</span></div>
        </>}
      </div>
      <div className="remote-transport">
        <IconButton label={item.episodes && ep > 1 ? '上一集' : '上一个视频'} icon="skip_previous" size={25} onClick={() => switchItem(-1)} />
        <IconButton label="后退 10 秒" icon="replay_10" size={27} onClick={() => jump(-10)} disabled={live || position === 0} />
        <IconButton label={paused ? '播放' : '暂停'} icon={paused ? 'play_arrow' : 'pause'} size={32} className="remote-play" onClick={pause} />
        <IconButton label="快进 10 秒" icon="forward_10" size={27} onClick={() => jump(10)} disabled={live || position >= item.length} />
        <IconButton label={item.episodes && ep < item.episodes ? '下一集' : '下一个视频'} icon="skip_next" size={25} onClick={() => switchItem(1)} />
      </div>
      <div className="remote-volume">
        <IconButton label={volume ? '静音' : '取消静音'} icon={volume ? 'volume_up' : 'volume_off'} size={20} onClick={() => {
          if (volume) setRestoreVolume(volume)
          setPref('volume', volume ? 0 : restoreVolume)
        }} />
        <Range label="音量" value={volume} onChange={value => setPref('volume', value)} />
        <span>{volume}%</span>
      </div>
      <div className="remote-quick">
        <button onClick={() => setSheet('speed')} disabled={live} title="播放速度"><Icon name="speed" size={20} />{speed}x</button>
        <button onClick={() => { showEpisodes(Boolean(item.episodes)); setSheet('queue') }}><Icon name="playlist_play" size={20} />{item.episodes ? '选集' : '列表'}</button>
        <button onClick={() => setSheet('audio')} title={audio}><Icon name={audio === '耳机' ? 'headphones' : 'speaker'} size={20} />输出</button>
        <button onClick={() => open('timer')} title={timer} className={hasTimer ? 'remote-accent' : ''}><Icon name="timer" size={20} />{hasTimer ? '已定时' : '定时'}</button>
      </div>
    </div>
    {sheet && <div className="remote-overlay" onClick={() => setSheet(null)}>
      <div className="remote-sheet" role="dialog" aria-modal="true" tabIndex={-1} ref={modal}
        aria-label={sheetTitles[sheet]} onClick={event => event.stopPropagation()}>
        <header><h3>{sheet === 'queue' && listMode ? `${item.title} · 选集` : sheetTitles[sheet]}</h3>
          <IconButton icon="close" label="关闭" onClick={() => setSheet(null)} /></header>
        {sheet === 'speed' && <div className="remote-options">
          {[0.5, 0.75, 1, 1.25, 1.5, 2].map(value => <button key={value} aria-pressed={value === speed} onClick={() => choose('speed', value)}>{value}x</button>)}
        </div>}
        {sheet === 'audio' && ['系统默认', '扬声器', '耳机', '显示器音频'].map((value, index) =>
          <button className="remote-item" key={value} onClick={() => choose('audio', value)} aria-pressed={audio === value}>
            <Icon name={['volume_up', 'speaker', 'headphones', 'desktop_windows'][index]} />
            <span className="grow">{value}</span>{value === audio && <Icon name="check" />}
          </button>)}
        {sheet === 'queue' && <>
          {item.episodes && <Button kind="ghost" icon={listMode ? 'playlist_play' : 'view_list'} onClick={() => showEpisodes(!listMode)}>
            {listMode ? '全部节目' : '返回选集'}
          </Button>}
          {listMode ? <div className="remote-options remote-episodes">{Array.from({length: item.episodes ?? 1}, (_, i) =>
            <button key={i} aria-label={`第 ${i+1} 集`} aria-pressed={ep === i+1} onClick={() => {
              play(current, mode, i+1)
              setSheet(null)
            }}>{i+1}</button>)}</div> : media.map(entry =>
            <button key={entry.id} className="remote-item" aria-pressed={entry.id === current} onClick={() => {
              play(entry.id, entry.type === '直播' ? 'live' : 'local', 1)
              setSheet(null)
            }}><Poster id={entry.id}/><span className="grow">{entry.title}</span>
              {entry.episodes && <small>{entry.episodes} 集</small>}
            </button>)}
        </>}
        {sheet === 'sleep' && <>
          <p>休眠会暂停播放并断开遥控。预览时仅演示暂停，电脑不会真的休眠。</p>
          <div className="remote-confirm">
            <Button onClick={() => setSheet(null)}>取消</Button>
            <Button kind="primary" onClick={() => {
              if (!paused) pause()
              setSheet(null)
              notify('已模拟休眠，播放已暂停')
            }}>模拟休眠</Button>
          </div>
        </>}
      </div>
    </div>}
  </div>
}

export default function Remote() {
  const { page, go, prefs, open, notify } = useApp()
  const [code, setCode] = useState('482619')
  if (page === 'phone') return <div className="remote-standalone"><RemoteControls standalone /></div>
  return <div className="remote-root">
    <div className="remote-layout">
      <div className="remote-pair">
        <div className="remote-title"><Icon name="smartphone" size={22} /><h2>配对手机</h2></div>
        <div className="remote-destination"><Icon name="desktop_windows" size={18} /><span>{String(prefs.name)}</span></div>
        <div className="remote-code">
          <PairCode />
          <div><div className="remote-code-caption">配对码示意<IconButton label="刷新示例配对码" icon="refresh" size={15} onClick={() => {
            setCode(String(Math.floor(100000 + Math.random() * 900000)))
            notify('示例配对码已刷新')
          }} /></div>
            <strong>{code.slice(0, 3)} {code.slice(3)}</strong>
            <p>当前为预览，暂不支持扫码连接。</p>
          </div>
        </div>
        <div className="remote-note"><Icon name="wifi" size={20}/><div>同一局域网<p>手机连接家中 Wi-Fi，电脑可插网线。</p></div></div>
        <div className="remote-note"><Icon name="shield-check" size={20}/><div>首次连接需确认<p>仅允许已配对的手机控制播放。</p></div></div>
        <div className="remote-pair-actions">
          <Button kind="primary" icon="open_in_new" onClick={() => go('phone')}>打开遥控器</Button>
          <Button kind="ghost" onClick={() => open('diagnostics')}>连接诊断</Button>
        </div>
      </div>
      <div className="remote-preview"><RemoteControls standalone={false} /></div>
    </div>
  </div>
}

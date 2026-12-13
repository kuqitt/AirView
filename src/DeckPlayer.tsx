import { useEffect, useMemo, useRef, useState, type CSSProperties } from 'react'
import Hls from 'hls.js'
import { clock, type Value } from './media'
import type { Track } from './deck'
import { Caption } from './Shell'
import { Button, Icon, IconButton, Range, Toggle, useApp } from './ui'
import './player.css'
import './deck-player.css'

const panels = { queue: '播放列表', audio: '声音', display: '画面', subtitle: '字幕', speed: '播放速度', mini: '悬浮小窗' }
type Panel = keyof typeof panels
const shortcuts = [
  ['play', 'Space'], ['seekBack', 'Left'], ['seekForward', 'Right'], ['louder', 'Up'], ['quieter', 'Down'],
  ['mute', 'M'], ['full', 'F'], ['mini', 'P'], ['hide', 'Ctrl + H'],
]
const level = (value: unknown, fallback: number, min = 0, max = 100) =>
  Number.isFinite(Number(value)) ? Math.min(max, Math.max(min, Number(value))) : fallback
const durationOf = (video: HTMLVideoElement) => Number.isFinite(video.duration) ? video.duration : 0
const localFile = (item: Track) => Boolean(item.path && item.url.startsWith('https://media.airview.local/'))

function timestamp(value: string) {
  return value.replace(',', '.').split(':').reduce((seconds, part) => seconds * 60 + Number(part), 0)
}

function parseSubtitles(source: string) {
  const cues = []
  for (const block of source.replace(/^\uFEFF/, '').replace(/\r\n?/g, '\n').split(/\n[ \t]*\n+/)) {
    // Both SRT and WebVTT permit an identifier before the timestamp line.
    const match = block.trim().match(/^(?:[^\n]*\n)?((?:\d+:)?\d{2}:\d{2}[.,]\d+)[ \t]*-->[ \t]*((?:\d+:)?\d{2}:\d{2}[.,]\d+)[^\n]*\n([\s\S]+)/)
    if (!match) continue
    const start = timestamp(match[1]), end = timestamp(match[2])
    if (Number.isFinite(end) && end > start) cues.push({ start, end, text: match[3].replace(/<br\s*\/?>/gi, '\n') })
  }
  return cues
}

function useCaptions(source: string, offset: number) {
  const videoRef = useApp().deck!.videoRef
  const trackRef = useRef<TextTrack | null>(null)
  const cues = useMemo(() => parseSubtitles(source), [source])
  const [text, setText] = useState('')
  useEffect(() => {
    const video = videoRef.current
    setText('')
    if (!video || !cues.length) return
    const track = trackRef.current ??= video.addTextTrack('subtitles', '外挂字幕')
    // Let the media clock handle overlapping cues, seeks and rate changes. Only render plain text.
    track.mode = 'hidden'
    const update = () => setText(Array.from(track.activeCues ?? [], cue =>
      (cue as VTTCue).getCueAsHTML().textContent).join('\n'))
    track.addEventListener('cuechange', update)
    for (const cue of cues) {
      if (cue.end + offset > 0) track.addCue(new VTTCue(Math.max(0, cue.start + offset), cue.end + offset, cue.text))
    }
    update()
    return () => {
      track.removeEventListener('cuechange', update)
      for (const cue of Array.from(track.cues ?? [])) track.removeCue(cue)
      track.mode = 'disabled'
    }
  }, [videoRef, cues, offset])
  return { text, count: cues.length }
}

function mediaError(error: MediaError | null) {
  switch (error?.code) {
    case MediaError.MEDIA_ERR_NETWORK: return '读取中断，请检查网络或文件是否仍然可用。'
    case MediaError.MEDIA_ERR_DECODE: return '无法解码此媒体。'
    case MediaError.MEDIA_ERR_ABORTED: return '加载已中断，请重新打开。'
    default: return '文件或链接不可用，或当前格式不受支持。'
  }
}

function useSource(item: Track) {
  const { deck, prefs, notify, airplay } = useApp()
  const { videoRef, onPaused } = deck!
  const [error, setError] = useState('')
  const [waiting, setWaiting] = useState(true)
  const [live, setLive] = useState(false)
  const [audioOnly, setAudioOnly] = useState(item.kind === 'audio')
  const hls = useRef<Hls | null>(null)
  const started = useRef(false)
  const resume = useRef(prefs.resume === false ? 0 : item.position)
  const intro = level(prefs.skipIntro, 0, 0, 180), outro = level(prefs.skipOutro, 0, 0, 180)

  useEffect(() => {
    const video = videoRef.current!
    const source = item.url
    const playlist = /\.m3u8(?:[?#]|$)/i.test(source) || /\.m3u8$/i.test(item.path ?? '')
    if (playlist && Hls.isSupported()) {
      const stream = new Hls({ enableWorker: false, liveDurationInfinity: true })
      hls.current = stream
      let recovered = false
      stream.on(Hls.Events.ERROR, (_, data) => {
        if (!data.fatal) return
        if (data.type === Hls.ErrorTypes.MEDIA_ERROR && !recovered) {
          recovered = true
          stream.recoverMediaError()
          return
        }
        setError(data.type === Hls.ErrorTypes.NETWORK_ERROR
          ? '无法读取播放列表或分片，请检查链接、网络和站点的跨域访问权限。'
          : '当前设备无法播放此 HLS 视频。')
      })
      stream.loadSource(source)
      stream.attachMedia(video)
    } else {
      video.src = source
    }
    return () => {
      video.pause()
      hls.current?.destroy()
      hls.current = null
      video.removeAttribute('src')
      video.load()
    }
  }, [item.url, item.path, videoRef])

  useEffect(() => {
    if (!error) return
    hls.current?.stopLoad()
    videoRef.current?.pause()
    onPaused(true)
    deck!.onError()
  }, [error])

  function loaded(video: HTMLVideoElement) {
    const length = durationOf(video)
    setAudioOnly(!video.videoWidth && item.kind !== 'video')
    if (started.current) return
    started.current = true
    if (length) {
      const saved = resume.current > 0 && resume.current < length ? resume.current : 0
      const beginning = intro + outro < length ? intro : 0
      const position = Math.max(saved, beginning)
      if (position > 0) video.currentTime = position
    }
    deck!.onTime(video.currentTime, length)
    // Visiting the player via the sidebar can remount the last file without a new play request.
    if (airplay.state === 'connecting' || airplay.state === 'streaming') {
      setWaiting(false)
      onPaused(true)
      notify('AirPlay 正在使用中，已暂停电脑播放。')
      return
    }
    void video.play().catch(reason => {
      if (video !== videoRef.current || reason.name === 'AbortError') return
      setWaiting(false)
      onPaused(true)
      if (reason.name === 'NotAllowedError') notify('请点击播放按钮开始播放。')
      else setError(mediaError(video.error))
    })
  }

  function update(video: HTMLVideoElement) {
    if (!started.current || video.readyState === 0 || error) return
    const length = durationOf(video)
    if (outro && intro + outro < length && video.currentTime >= length - outro && video.currentTime < length &&
      !video.paused && !video.seeking) video.currentTime = length
    deck!.onTime(video.currentTime, length)
  }

  return { error, waiting, live, audioOnly, events: {
    onLoadedMetadata: () => loaded(videoRef.current!),
    onDurationChange: () => {
      setLive(videoRef.current!.duration === Infinity)
      update(videoRef.current!)
    },
    onWaiting: () => setWaiting(true),
    onCanPlay: () => setWaiting(false),
    onPlaying: () => { setWaiting(false); onPaused(false) },
    onPlay: () => onPaused(false),
    onPause: () => onPaused(true),
    onTimeUpdate: () => update(videoRef.current!),
    onEnded: () => deck!.ended(),
    onError: () => { if (!hls.current) setError(mediaError(videoRef.current?.error ?? null)) },
  } }
}

// Once a media element is attached to Web Audio it cannot be detached. Keep the
// native path until an effect is requested and the output device is ready.
type OutputContext = AudioContext & { sinkId?: string; setSinkId?: (id: string) => Promise<void> }
export const canProcessAudio = typeof AudioContext !== 'undefined' && 'createMediaElementSource' in AudioContext.prototype &&
  (!('setSinkId' in HTMLMediaElement.prototype) || 'setSinkId' in AudioContext.prototype)

function makeEffects(context: OutputContext, video: HTMLVideoElement) {
  const speech = context.createBiquadFilter()
  speech.type = 'peaking'
  speech.frequency.value = 2200
  speech.Q.value = .85
  speech.gain.value = 4
  const night = context.createDynamicsCompressor()
  night.threshold.value = -26
  night.knee.value = 14
  night.ratio.value = 5
  night.attack.value = .008
  night.release.value = .25
  const master = context.createGain()
  master.gain.value = 1
  master.connect(context.destination)
  const source = context.createMediaElementSource(video)
  let delay: DelayNode | undefined
  function route(voice: boolean, compress: boolean, seconds: number) {
    // A fresh delay line prevents old audio from leaking through a seek or pause.
    function reconnect() {
      source.disconnect(); speech.disconnect(); night.disconnect(); delay?.disconnect()
      let node: AudioNode = source
      if (voice) node = node.connect(speech)
      if (compress) node = node.connect(night)
      if (seconds > 0) {
        delay = context.createDelay(1)
        delay.delayTime.value = seconds
        node = node.connect(delay)
      }
      node.connect(master)
    }
    reconnect()
    if (!seconds) return
    video.addEventListener('seeking', reconnect)
    video.addEventListener('pause', reconnect)
    return () => {
      video.removeEventListener('seeking', reconnect)
      video.removeEventListener('pause', reconnect)
    }
  }
  return { context, route, master }
}
type EffectGraph = ReturnType<typeof makeEffects>
const effectGraphs = new WeakMap<HTMLMediaElement, EffectGraph>()

function useEffects(item: Track, sink: string) {
  const { deck, prefs, notify } = useApp()
  const { videoRef } = deck!
  const [failed, setFailed] = useState(false)
  const [audio, setAudio] = useState<EffectGraph>()
  const local = localFile(item)
  const voice = prefs.voice === true, night = prefs.nightVolume === true
  const delay = level(prefs.audioDelay, 0, 0, 1000) / 1000
  const enabled = local && canProcessAudio && (voice || night || delay > 0)
  useEffect(() => {
    const video = videoRef.current!
    if (!enabled || effectGraphs.has(video)) return
    let context: OutputContext | undefined
    let canceled = false, timeout = 0
    async function start() {
      try {
        const Constructor = window.AudioContext
        if (!Constructor) throw new Error()
        context = new Constructor() as OutputContext
        // Request audio activation synchronously while the enabling switch is still in a user gesture.
        const running = context.state === 'running' ? Promise.resolve() : context.resume()
        await Promise.race([
          Promise.all([running, sink ? context.setSinkId!(sink) : undefined]),
          new Promise((_, reject) => { timeout = window.setTimeout(reject, 1500) }),
        ])
        if (canceled) return
        if (context.state !== 'running') throw new Error()
        if (video.crossOrigin !== 'anonymous') throw new Error()
        const graph = makeEffects(context, video)
        effectGraphs.set(video, graph)
        setAudio(graph)
        setFailed(false)
      } catch {
        if (!canceled) {
          setFailed(true)
          notify('此设备暂时无法启用音效，已保留原声播放。')
          if (context && context.state !== 'closed') void context.close().catch(() => {})
        }
      } finally { clearTimeout(timeout) }
    }
    void start()
    return () => {
      canceled = true
      clearTimeout(timeout)
      if (context && context.state !== 'closed' && !effectGraphs.has(video)) void context.close().catch(() => {})
    }
  }, [enabled, sink, videoRef])
  useEffect(() => {
    if (!audio) return
    const video = videoRef.current!
    const resume = () => { if (audio.context.state === 'suspended') void audio.context.resume().catch(() => {}) }
    video.addEventListener('play', resume)
    return () => video.removeEventListener('play', resume)
  }, [videoRef, audio])
  useEffect(() => {
    // Once connected, bypass DSP through the same output even with all effects off.
    return audio?.route(enabled && voice, enabled && night, enabled ? delay : 0)
  }, [audio, enabled, voice, night, delay])
  useEffect(() => {
    const video = videoRef.current!
    return () => {
      const graph = effectGraphs.get(video)
      if (!graph) return
      effectGraphs.delete(video)
      void graph.context.close().catch(() => {})
    }
  }, [videoRef])
  const status = !local ? '音效仅用于本地文件、家庭 NAS 和已传到电脑的文件。'
    : !canProcessAudio ? '当前播放器不支持本地音效，使用原声播放。'
    : failed && enabled ? '本地音效未能启用，播放器仍使用原声。重新打开文件可重试。' : ''
  return { audio, enabled, status, voice }
}

function useSound(item: Track) {
  const { deck, prefs, setPref, notify } = useApp()
  const { videoRef, fade } = deck!
  const volume = level(prefs.volume, 60)
  const speed = level(prefs.speed, 1, 0.5, 3)
  const sink = String(prefs.sinkId ?? '')
  const { audio, enabled, status, voice } = useEffects(item, sink)
  const last = useRef(volume || 60)
  useEffect(() => {
    const video = videoRef.current!
    if (volume) last.current = volume
    const gain = volume / 100 * level(fade, 1, 0, 1)
    // Fade after compression, and leave headroom for the 4 dB speech boost.
    if (audio) audio.master.gain.value = gain * (enabled && voice ? 10 ** (-4 / 20) : 1)
    video.volume = audio ? 1 : gain
    video.muted = volume === 0
  }, [videoRef, volume, fade, audio, enabled, voice])
  useEffect(() => {
    const video = videoRef.current!
    video.defaultPlaybackRate = speed
    video.playbackRate = speed
  }, [videoRef, speed])
  useEffect(() => {
    const output = audio?.context ?? videoRef.current!
    if (!output.setSinkId || sink === output.sinkId) return
    let canceled = false
    output.setSinkId(sink).catch(() => {
      if (canceled) return
      setPref('sinkId', '')
      notify('所选音频设备不可用，请检查系统的声音输出设置。')
    })
    return () => { canceled = true }
  }, [videoRef, sink, audio])
  return { speed, volume, status, mute: () => setPref('volume', volume ? 0 : last.current) }
}

export function useSoundOutputs() {
  const [devices, setDevices] = useState<MediaDeviceInfo[]>([])
  const available = !!navigator.mediaDevices?.enumerateDevices && 'setSinkId' in HTMLMediaElement.prototype
  useEffect(() => {
    if (!available) return
    const media = navigator.mediaDevices
    let canceled = false
    async function refresh() {
      const all = await media.enumerateDevices().catch(() => [])
      if (!canceled) setDevices(all.filter(device =>
        device.kind === 'audiooutput' && device.deviceId && device.deviceId !== 'default'))
    }
    void refresh()
    media.addEventListener('devicechange', refresh)
    return () => { canceled = true; media.removeEventListener('devicechange', refresh) }
  }, [available])
  return { available, devices }
}

function SoundOutput() {
  const { prefs, setPref } = useApp()
  const { available, devices } = useSoundOutputs()
  const sink = String(prefs.sinkId ?? '')
  return <label className="stack player-field">输出设备
    <select value={sink} disabled={!available} onChange={e => setPref('sinkId', e.target.value)}>
      <option value="">系统默认</option>
      {sink && !devices.some(d => d.deviceId === sink) && <option value={sink}>已选择的音频设备</option>}
      {devices.map((d, i) => <option key={d.deviceId} value={d.deviceId}>{d.label || `音频输出 ${i + 1}`}</option>)}
    </select>
    {!devices.length && <small>可在 Windows 声音设置中切换默认设备。</small>}
  </label>
}

const scenes = [
  { name: '原画', brightness: 100, contrast: 100, color: 100, subtitleColor: '白色' },
  { name: '电影', brightness: 98, contrast: 110, color: 105, subtitleColor: '白色' },
  { name: '夜间', brightness: 70, contrast: 92, color: 90, subtitleColor: '暖黄' },
  { name: '护眼', brightness: 88, contrast: 95, color: 82, subtitleColor: '暖黄' },
]
const sceneFields = ['brightness', 'contrast', 'color', 'subtitleColor'] as const

function SceneModes() {
  const { prefs, setPref } = useApp()
  const active = scenes.find(scene => sceneFields.every(key => (prefs[key] ?? scenes[0][key]) === scene[key]))
  function apply(scene: typeof scenes[number]) {
    if (scene === active) return
    // Keep the initial settings while comparing several presets, including across episodes.
    if (!prefs.sceneRestore || !active) {
      for (const key of sceneFields) setPref(`sceneBefore.${key}`, prefs[key] ?? scenes[0][key])
      setPref('sceneRestore', true)
    }
    for (const key of sceneFields) setPref(key, scene[key])
  }
  function restore() {
    for (const key of sceneFields) setPref(key, prefs[`sceneBefore.${key}`] ?? scenes[0][key])
    setPref('sceneRestore', false)
  }
  return <div className="stack player-field">
    <div className="row">
      <span className="grow">场景模式</span>
      {prefs.sceneRestore ? <button className="deck-restore" onClick={restore}>恢复之前的设置</button> : <small>画面与字幕颜色</small>}
    </div>
    <div role="group" aria-label="场景模式" className="choices deck-scenes">
      {scenes.map(scene => <button key={scene.name} aria-pressed={active === scene} onClick={() => apply(scene)}
        title={`亮度 ${scene.brightness}% · 对比度 ${scene.contrast}% · 饱和度 ${scene.color}% · ${scene.subtitleColor}字幕`}>
        {scene.name}
      </button>)}
    </div>
  </div>
}

function PlayerMenu({ panel, close, count, soundStatus }: { panel: Panel; close: () => void; count: number; soundStatus: string }) {
  const { deck, prefs, setPref, open, command } = useApp()
  const { current, items, play, pickSubtitle, pickFiles, external } = deck!
  function slider(key: string, label: string, fallback: number, min: number, max: number, unit = '%', step = 1) {
    const value = level(prefs[key], fallback, min, max)
    return <div className="stack player-field">
      <div className="row"><span className="grow">{label}</span><output>{value}{unit}</output></div>
      <Range label={label} value={value} min={min} max={max} step={step} onChange={v => setPref(key, v)} />
    </div>
  }
  function options(key: string, title: string, values: Value[], fallback = values[0]) {
    return <div className="stack player-field"><span>{title}</span><div className="choices">
      {values.map(v => <button key={String(v)} aria-pressed={(prefs[key] ?? fallback) === v}
        onClick={() => setPref(key, v)}>{String(v)}{key === 'speed' && 'x'}</button>)}
    </div></div>
  }
  function toggle(key: string, title: string, fallback = true) {
    return <div className="row"><span className="grow">{title}</span>
      <Toggle label={title} checked={Boolean(prefs[key] ?? fallback)} onChange={v => setPref(key, v)} />
    </div>
  }
  return <aside className={`player-menu stack${panel === 'display' ? ' deck-picture' : ''}`} aria-label={panels[panel]}>
    <div className="row"><h3 className="grow">{panels[panel]}</h3><IconButton label="关闭面板" icon="close" onClick={close} /></div>
    {panel === 'queue' && <>
      <div className="row deck-add">
        <Button icon="folder_open" onClick={() => { close(); pickFiles() }}>打开文件</Button>
        <Button icon="link" onClick={() => { close(); open('link') }}>打开链接</Button>
      </div>
      {toggle('autoNext', '自动播放下一项')}
      <div>{items.map(item => <button className="queue-item row" key={item.id} title={item.title}
        aria-pressed={current?.id === item.id} onClick={() => { close(); play(item.id) }}>
        <Icon name={item.kind === 'audio' ? 'music_note' : item.kind === 'link' ? 'link' : 'file-video'} size={20} />
        <span className="grow ellipsis">{item.title}<small className="ellipsis">{item.origin}{item.duration > 0 && ` · ${clock(item.duration)}`}</small></span>
        {current?.id === item.id && <Icon name="audio-lines" />}
      </button>)}</div>
      <Button icon="open_in_new" onClick={external}>{current?.path ? '用系统播放器打开' : '用浏览器打开'}</Button>
    </>}
    {panel === 'speed' && <>
      {options('speed', '倍速', [.5, .75, 1, 1.25, 1.5, 1.75, 2, 3], 1)}
      {toggle('resume', '继续上次播放')}
      {slider('skipIntro', '跳过片头', 0, 0, 180, ' 秒', 5)}
      {slider('skipOutro', '跳过片尾', 0, 0, 180, ' 秒', 5)}
      <small>片头从下次打开时开始跳过。短于跳过时长的片源会完整播放。</small>
    </>}
    {panel === 'audio' && <>
      <SoundOutput />
      {slider('volume', '音量', 60, 0, 100)}
      {current && localFile(current) && canProcessAudio && <div className="stack deck-effects">
        <small>本地文件音效</small>
        {toggle('voice', '人声增强', false)}
        {toggle('nightVolume', '夜间音量均衡', false)}
        {slider('audioDelay', '音频延迟', 0, 0, 1000, ' ms', 10)}
      </div>}
      {soundStatus && <small role="status">{soundStatus}</small>}
    </>}
    {panel === 'subtitle' && <>
      {toggle('subtitle', '显示字幕')}
      <div className="stack player-field">
        <Button icon="folder_open" onClick={() => { setPref('subtitle', true); pickSubtitle() }}>
          {count ? '更换外挂字幕' : '加载外挂字幕'}
        </Button>
        <small role="status">{count ? `已加载 ${count} 条字幕` : current?.subtitle ? '未找到有效字幕，请检查文件格式。' : '支持 SRT 和 WebVTT 文件'}</small>
      </div>
      {toggle('subtitleMatch', '自动加载同名字幕')}
      {options('subtitleColor', '字幕颜色', ['白色', '暖黄', '浅青'])}
      {slider('subtitleSize', '字号', 22, 12, 48, ' px')}
      {slider('captionOffset', '字幕延迟', 0, -5, 5, ' 秒', .1)}
    </>}
    {panel === 'display' && <>
      <SceneModes />
      {options('ratio', '画面比例', ['自适应', '原始比例', '填满屏幕', '智能裁边', '自定义'])}
      {prefs.ratio === '自定义' && slider('zoom', '缩放', 100, 50, 200)}
      {slider('brightness', '亮度', 100, 20, 150)}
      {slider('contrast', '对比度', 100, 0, 150)}
      {slider('color', '饱和度', 100, 0, 180)}
      <Button icon="replay" onClick={() => {
        setPref('ratio', '自适应')
        for (const key of ['zoom', 'brightness', 'contrast', 'color']) setPref(key, 100)
      }}>恢复默认画面</Button>
    </>}
    {panel === 'mini' && <>
      {slider('opacity', '小窗不透明度', 100, 30, 100)}
      <Button icon="picture-in-picture-2" onClick={() => { close(); command('mini') }}>进入小窗</Button>
    </>}
  </aside>
}

function EmptyPlayer() {
  const { deck, open, go, leave } = useApp()
  return <div className="player deck deck-empty">
    <Caption><IconButton label="返回" icon="arrow_back" onClick={leave} /><h3>播放器</h3></Caption>
    <div className="stack deck-empty-actions">
      <Icon name="monitor-play" size={56} />
      <Button icon="folder_open" kind="primary" onClick={deck!.pickFiles}>打开文件</Button>
      <div className="row">
        <Button icon="link" kind="ghost" onClick={() => open('link')}>打开链接</Button>
        <Button icon="video_library" kind="ghost" onClick={() => go('library')}>影音库</Button>
      </div>
    </div>
  </div>
}

function Playback({ item, covered, cover }: { item: Track; covered: boolean; cover: (value: boolean) => void }) {
  const { deck, prefs, setPref, win, command, leave, open } = useApp()
  const { paused, position, duration, videoRef, toggle, step, seek, deadline, star, items } = deck!
  const { mini, fullscreen } = win
  const source = item.path ? '电脑独立播放 · 手机可锁屏' : `${item.origin || '网络链接'} · 锁屏取决于片源`
  const [panel, select] = useState<Panel | null>(null)
  const [idle, setIdle] = useState(false)
  const { error, waiting, live, audioOnly, events } = useSource(item)
  const { text, count } = useCaptions(item.subtitle ?? '', level(prefs.captionOffset, 0, -5, 5))
  const { volume, speed, mute, status: soundStatus } = useSound(item)
  const clickTimer = useRef(0)
  const idleTimer = useRef(0)
  function wake() {
    setIdle(false)
    clearTimeout(idleTimer.current)
    idleTimer.current = window.setTimeout(() => setIdle(true), 3000)
  }
  useEffect(() => {
    wake()
    return () => { clearTimeout(clickTimer.current); clearTimeout(idleTimer.current) }
  }, [paused, mini, fullscreen, panel, covered])
  const quiet = idle && !paused && !waiting && !error && !panel && !covered
  function changeMode(mode: 'mini' | 'fullscreen') { select(null); command(mode) }
  function togglePanel(next: Panel) { select(panel === next ? null : next) }
  function handleClick() {
    if (panel) return select(null)
    if (error) return
    clearTimeout(clickTimer.current)
    clickTimer.current = window.setTimeout(toggle, 220)
  }
  function privacy() { select(null); cover(!covered) }
  function skip(by: number) {
    if (duration > 0 && !live) seek(level(position + by, position, 0, duration))
  }

  useEffect(() => {
    function keydown(e: KeyboardEvent) {
      if (e.defaultPrevented || e.isComposing || document.querySelector('dialog[open]')) return
      if (e.key === 'Escape' && (covered || panel)) {
        e.preventDefault(); cover(false); select(null); return
      }
      if (e.target instanceof HTMLSelectElement || e.target instanceof HTMLTextAreaElement ||
        (e.target instanceof HTMLInputElement && (e.target.type !== 'range' || e.key.startsWith('Arrow')))) return
      const key = e.key === ' ' ? 'Space' : e.key.startsWith('Arrow') ? e.key.slice(5) : e.key.toUpperCase()
      const combo = [e.ctrlKey && 'Ctrl', e.altKey && 'Alt', e.shiftKey && 'Shift', e.metaKey && 'Win', key].filter(Boolean).join(' + ')
      const action = shortcuts.find(([name, fallback]) => (prefs[`hotkey.${name}`] ?? fallback) === combo)?.[0]
      if (!action || (covered && action !== 'hide')) return
      e.preventDefault()
      if (e.repeat && !['seekBack', 'seekForward', 'louder', 'quieter'].includes(action)) return
      wake()
      switch (action) {
        case 'play': if (!error) toggle(); break
        case 'seekBack': skip(-10); break
        case 'seekForward': skip(10); break
        case 'louder': setPref('volume', Math.min(100, volume + 5)); break
        case 'quieter': setPref('volume', Math.max(0, volume - 5)); break
        case 'mute': mute(); break
        case 'full': changeMode('fullscreen'); break
        case 'mini': changeMode('mini'); break
        case 'hide': privacy(); break
      }
    }
    window.addEventListener('keydown', keydown, true)
    return () => window.removeEventListener('keydown', keydown, true)
  })

  const ratio = prefs.ratio
  const picture: CSSProperties = {
    objectFit: ratio === '智能裁边' ? 'cover' : ratio === '填满屏幕' ? 'fill' : ratio === '原始比例' ? 'scale-down' : 'contain',
    transform: ratio === '自定义' ? `scale(${level(prefs.zoom, 100, 50, 200) / 100})` : undefined,
    filter: `brightness(${level(prefs.brightness, 100, 20, 150)}%) contrast(${level(prefs.contrast, 100, 0, 150)}%) saturate(${level(prefs.color, 100, 0, 180)}%)`,
  }
  function tool(name: Panel, icon: string) {
    return <IconButton label={panels[name]} icon={icon} size={20} aria-pressed={panel === name} onClick={() => togglePanel(name)} />
  }
  return <div className={`player deck${mini ? ' mini' : ''}${quiet ? ' deck-quiet' : ''}`}
    onMouseMove={wake} onPointerDown={wake} onFocus={wake}>
    <div className="deck-content" inert={covered}>
      <div className="screen" onClick={handleClick} onDoubleClick={() => {
        clearTimeout(clickTimer.current); changeMode('fullscreen')
      }}>
        <video ref={videoRef} crossOrigin={localFile(item) ? 'anonymous' : undefined} style={picture} playsInline disablePictureInPicture {...events} />
        {error ? <div className="stack deck-error" role="alert" onDoubleClick={e => e.stopPropagation()}>
          <Icon name="error_outline" size={32} />
          <p>{error}</p>
          <div className="row">
            <Button icon="refresh" onClick={() => deck!.play(item.id)}>重试</Button>
            <Button kind="primary" icon="open_in_new" onClick={deck!.external}>{item.path ? '用系统播放器打开' : '用浏览器打开'}</Button>
          </div>
        </div> : <>
          {audioOnly && <div className="stack deck-audio">
            <Icon name="audio-lines" size={72} /><h1 className="ellipsis">{item.title}</h1><p>{item.origin}</p>
          </div>}
          {waiting && <div className="row deck-wait" role="status"><Icon name="sync" />正在缓冲…</div>}
          {prefs.subtitle !== false && text && <div className="captions" style={{
            fontSize: level(prefs.subtitleSize, 22, 12, mini ? 20 : 48),
            color: prefs.subtitleColor === '暖黄' ? '#ffe293' : prefs.subtitleColor === '浅青' ? '#95ffee' : '#fff',
          }}>{text}</div>}
        </>}
      </div>
      {!mini ? <Caption>
        <IconButton icon="arrow_back" label="返回" onClick={leave} size={21} />
        <h3 className="ellipsis" title={item.title}>{item.title}</h3>
        <span className="play-source ellipsis" title={source}>{source}</span>
      </Caption> : <div className="mini-caption row" onMouseDown={e => {
        if (e.button === 0 && !(e.target as Element).closest('button')) command('drag')
      }}>
        <strong className="grow ellipsis">{item.title}</strong>
        <IconButton label={win.pinned ? '取消置顶' : '窗口置顶'} icon={win.pinned ? 'pin-off' : 'push_pin'} aria-pressed={win.pinned} onClick={() => command('pin')} />
        <IconButton label="还原窗口" icon="maximize" onClick={() => changeMode('mini')} />
        <IconButton label="退出播放" icon="close" onClick={leave} />
      </div>}
      <div className="transport">
        {!error && !live && duration > 0 && <Range label="播放进度" value={level(position, 0, 0, duration)} max={duration} step={.1} onChange={seek} />}
        <div className="row controls">
          <IconButton icon={paused ? 'play_arrow' : 'pause'} size={31} label={paused ? '播放' : '暂停'} disabled={!!error} onClick={toggle} />
          {!mini && items.length > 1 && <>
            <IconButton label="上一个" icon="skip_previous" size={25} onClick={() => step(-1)} />
            <IconButton label="下一个" icon="skip_next" size={25} onClick={() => step(1)} />
          </>}
          <div className="elapsed">{live ? '直播中' : <>{clock(position)}{duration > 0 && <span> / {clock(duration)}</span>}</>}</div>
          <div className="grow" />
          <div className="audio-level row">
            <IconButton icon={volume ? 'volume_up' : 'volume_off'} label={volume ? '静音' : '取消静音'} size={20} onClick={mute} />
            <Range label="音量" value={volume} onChange={v => setPref('volume', v)} />
          </div>
          {!mini && <>
            {!live && <button aria-label="播放速度" className="speed-btn" aria-pressed={panel === 'speed'} onClick={() => togglePanel('speed')}>{speed === 1 ? '倍速' : `${speed}x`}</button>}
            <IconButton label={item.favorite ? '取消收藏' : '收藏'} icon={item.favorite ? 'favorite' : 'favorite_border'} aria-pressed={item.favorite} onClick={() => star(item.id)} />
            {tool('audio', 'headphones')}
            {!audioOnly && tool('display', 'tune')}
            {tool('subtitle', 'subtitles')}
            <IconButton icon="moon" label="晚安定时" aria-pressed={deadline > Date.now() || deck!.remainingEpisodes > 0} onClick={() => { select(null); open('timer') }} />
            {tool('queue', 'list-video')}
          </>}
          <IconButton label="隐私遮屏" icon="visibility_off" onClick={privacy} />
          {!mini && <IconButton icon="picture-in-picture-2" label="悬浮小窗" title="悬浮小窗 · 右键调整不透明度"
            onClick={() => changeMode('mini')} onContextMenu={e => { e.preventDefault(); togglePanel('mini') }} />}
          <IconButton icon={fullscreen ? 'fullscreen_exit' : 'fullscreen'} label={fullscreen ? '退出全屏' : '全屏'} size={21} onClick={() => changeMode('fullscreen')} />
        </div>
      </div>
      {panel && !mini && <PlayerMenu panel={panel} close={() => select(null)} count={count} soundStatus={soundStatus} />}
    </div>
    {covered && <div className="privacy"><Button icon="visibility" onClick={privacy}>恢复画面</Button></div>}
  </div>
}

export function DeckPlayer() {
  const { current, runId } = useApp().deck!
  const [covered, cover] = useState(false)
  return current ? <Playback key={`${current.id}:${runId}`} item={current} covered={covered} cover={cover} /> : <EmptyPlayer />
}

export default DeckPlayer

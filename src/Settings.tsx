import { useState, type KeyboardEvent, type ReactNode } from 'react'
import { useApp, Icon, Toggle, Button, Range } from './ui'
import { airPlayNameIssue, MirrorChoice, useAirPlayStatus } from './AirPlayStatus'
import { appInfo } from './media'
import { send } from './native'
import { canProcessAudio, useSoundOutputs } from './DeckPlayer'
import { UpdatePanel } from './Update'
import { usageScope, useUsage } from './Usage'
import './settings.css'

const categories = ['常规', '投屏与隐私', '画面', '声音与字幕', '自动化', '快捷键', '关于']
const shortcuts = [
  ['play', '播放 / 暂停', 'Space'], ['seekBack', '后退 10 秒', 'Left'], ['seekForward', '快进 10 秒', 'Right'],
  ['louder', '增大音量', 'Up'], ['quieter', '减小音量', 'Down'], ['mute', '静音', 'M'],
  ['full', '切换全屏', 'F'], ['mini', '切换小窗', 'P'], ['hide', '隐私遮屏', 'Ctrl + H'],
]

function Group({ title, icon, children }: { title: string; icon: string; children: ReactNode }) {
  return <section className="config-group">
    <h3><Icon name={icon} size={19} />{title}</h3>
    <div className="panel config-list">{children}</div>
  </section>
}

function Field({ title, hint, children }: { title: string; hint?: string; children: ReactNode }) {
  return <div className="config-field">
    <div className="grow"><div>{title}</div>{hint && <p>{hint}</p>}</div>
    {children}
  </div>
}

function OutputDevice() {
  const { prefs, setPref } = useApp()
  const { available, devices } = useSoundOutputs()
  const sink = String(prefs.sinkId ?? '')
  return <Field title="输出设备" hint={devices.length ? '适用于悦投播放器，AirPlay 使用系统默认设备' : '可在 Windows 声音设置中切换默认设备'}>
    <select aria-label="输出设备" disabled={!available} value={sink} onChange={e => setPref('sinkId', e.target.value)}>
      <option value="">系统默认</option>
      {sink && !devices.some(d => d.deviceId === sink) && <option value={sink}>已选择的音频设备</option>}
      {devices.map((device, i) => <option key={device.deviceId} value={device.deviceId}>{device.label || `音频输出 ${i + 1}`}</option>)}
    </select>
  </Field>
}

function MirrorHotkeys() {
  const keys = [
    ['切换全屏', 'F', 'Alt + Enter', '双击画面'], ['退出全屏', 'Esc'],
    ['切换悬浮小窗', 'P'], ['窗口置顶或取消置顶', 'T'], ['顺时针旋转画面', 'R'],
    ['放大或缩小画面', 'Ctrl + 滚轮'], ['恢复自动适配', 'Ctrl + 0'],
    ['调整投屏音量', '滚轮'], ['静音或取消静音', 'M'],
    ['保存截图到「图片\\AirView」', 'Ctrl + S'], ['遮屏，在无线投屏页恢复画面', 'Ctrl + H'],
  ]
  return <Group title="AirPlay 镜像窗口" icon="airplay">
    {keys.map(([title, ...combos]) => <Field key={title} title={title}>
      <span className="config-combos">{combos.map(combo => <kbd key={combo}>{combo}</kbd>)}</span>
    </Field>)}
  </Group>
}

function Hotkeys() {
  const { prefs, setPref, notify, deck } = useApp()
  const [recording, record] = useState('')
  const current = ([key, , fallback]: string[]) => String(prefs[`hotkey.${key}`] ?? fallback)
  function capture(event: KeyboardEvent<HTMLButtonElement>, key: string) {
    if (key !== recording || event.key === 'Tab') return
    event.preventDefault()
    event.stopPropagation()
    if (event.key === 'Escape') return record('')
    if (event.repeat || ['Control', 'Alt', 'Shift', 'Meta'].includes(event.key)) return
    const names: Record<string, string> = { ' ': 'Space', ArrowLeft: 'Left', ArrowRight: 'Right', ArrowUp: 'Up', ArrowDown: 'Down' }
    const main = names[event.key] ?? event.key.toUpperCase()
    const combo = [event.ctrlKey && 'Ctrl', event.altKey && 'Alt', event.shiftKey && 'Shift', event.metaKey && 'Win', main].filter(Boolean).join(' + ')
    const conflict = shortcuts.find(item => item[0] !== key && current(item) === combo)
    if (conflict) return notify(`此快捷键已用于「${conflict[1]}」`)
    setPref(`hotkey.${key}`, combo)
    record('')
  }
  return <Group title={deck ? '本地播放器快捷键' : '播放与窗口'} icon="keyboard">
    {shortcuts.map(item => {
      const [key, title] = item
      return <Field key={key} title={title}>
        <button className="config-key" aria-label={`${title}快捷键：${current(item)}`}
          title="录入快捷键，按 Esc 取消" aria-pressed={recording === key}
          onClick={() => record(recording === key ? '' : key)} onBlur={() => record('')}
          onKeyDown={event => capture(event, key)}>
          {recording === key ? '请按下快捷键' : current(item)}
        </button>
      </Field>
    })}
    <div className="config-footer"><Button kind="ghost" icon="replay" onClick={() => {
      shortcuts.forEach(([key, , fallback]) => setPref(`hotkey.${key}`, fallback))
      notify('快捷键已恢复默认值')
    }}>恢复默认快捷键</Button></div>
  </Group>
}

const licenses = [
  ['Lucide / Feather', 'lucide/LICENSE-Lucide.txt'],
  ['LucidePNG', 'lucide/LICENSE.txt'],
  ['Google Material Icons', 'icons/LICENSE.txt'],
]

function About() {
  const { airplay } = useApp()
  const about = appInfo(airplay.state === 'preview')
  const [license, setLicense] = useState<string | null>(location.protocol === 'file:' ? null : '')
  async function readLicense() {
    if (license !== '') return
    try {
      const terms = await Promise.all(licenses.map(async ([, path]) => {
        const response = await fetch(`./${path}`)
        if (!response.ok) throw new Error()
        return response.text()
      }))
      setLicense([...new Set(terms)].join('\n\n'))
    } catch {
      setLicense(null)
    }
  }
  return <>
    <div className="config-brand">
      <img src="./art/airview.png" width="64" height="64" alt="" />
      <div><h2>AirView 悦投</h2><p>{about.edition}</p><p>{about.description}</p></div>
    </div>
    {airplay.state !== 'preview' && <Group title="在线更新" icon="cloud_queue"><UpdatePanel /></Group>}
    <Group title="素材与授权" icon="info_outline">
      <Field title="悦投桌面端" hint="源码公开，限非商业使用。独立接收器与第三方组件按各自许可分发。"><span className="muted">PolyForm Noncommercial 1.0.0</span></Field>
      <Field title="AirPlay 接收器" hint="基于 UxPlay 改编，源码和构建说明见 receiver/source。"><span className="muted">GPL-3.0-or-later</span></Field>
      <Field title="Lucide 图标" hint="Lucide Contributors · Feather · Everyx333 / LucidePNG"><span className="muted">ISC · MIT</span></Field>
      <Field title="Google Material Design Icons"><span className="muted">Apache License 2.0</span></Field>
      <Field title="品牌标志、快捷入口与示例封面"><span className="muted">AI 生成图像</span></Field>
      <details className="config-license" onToggle={event => { if (event.currentTarget.open) void readLicense() }}>
        <summary>查看图标许可全文<Icon name="expand_more" size={18} /></summary>
        {license === null ? <div className="config-links">{licenses.map(([name, path]) =>
          <a key={path} href={`./${path}`} target="_blank" rel="noopener noreferrer">{name}</a>
        )}</div> : <pre>{license || '正在读取…'}</pre>}
      </details>
    </Group>
  </>
}

export default function Settings() {
  const { prefs, setPref, open, notify, deck } = useApp()
  const usage = useUsage()
  const { preview, active, busy } = useAirPlayStatus()
  const nextStart = preview ? undefined : '下次开启 AirPlay 接收时生效'
  const [category, setCategory] = useState(categories[0])
  const toggle = (key: string, title: string, fallback: boolean, hint?: string) =>
    <Field title={title} hint={hint}><Toggle checked={Boolean(prefs[key] ?? fallback)}
      onChange={(value: boolean) => setPref(key, value)} label={title} /></Field>
  const select = (key: string, title: string, options: string[], hint?: string) =>
    <Field title={title} hint={hint}>
      <select aria-label={title} value={String(prefs[key] ?? options[0])} onChange={event => setPref(key, event.target.value)}>
        {options.map(value => <option key={value}>{value}</option>)}
      </select>
    </Field>
  const range = (key: string, title: string, min: number, max: number, step: number, unit: string, hint?: string, fallback = Math.max(min, 0)) => {
    const value = Math.max(min, Math.min(max, Number(prefs[key] ?? fallback)))
    return <Field title={title} hint={hint}>
      <div className="config-range"><Range label={title} min={min} max={max} step={step}
        value={value} onChange={next => setPref(key, next)} />
        <output>{value > 0 && min < 0 && '+'}{value}{unit}</output>
      </div>
    </Field>
  }
  return <div className="config-root">
    <nav className="config-tabs" aria-label="设置分类">
      {categories.map(name => <button key={name} onClick={() => setCategory(name)}
        aria-current={name === category ? 'page' : undefined}>{name}</button>)}
    </nav>
    <div className="config-sections">
      {category === '常规' && <>
        <Group title="外观与显示" icon="desktop_windows">
          <Field title="主题模式">
            <div role="group" aria-label="主题模式" className="config-theme">
              {[['dark', '深色'], ['light', '浅色'], ['system', '跟随系统']].map(([value, label]) =>
                <button key={value} aria-pressed={prefs.theme === value} onClick={() => setPref('theme', value)}>{label}</button>)}
            </div>
          </Field>
          {select('display', '播放显示器', [...(deck?.system.displays ?? ['主显示器', '显示器 2']), '当前窗口所在屏幕'],
            preview ? undefined : '把镜像窗口拖到另一块屏幕，悦投会记住你的选择')}
          {toggle('rememberWindow', '记住窗口位置和大小', true)}
        </Group>
        <Group title="设备与启动" icon="settings">
          <Field title="设备名称" hint={active || busy ? '重新开启接收后，手机上会显示新名称' : '在手机投屏列表中显示的名称'}>
            <input aria-label="设备名称" className="config-name" type="text" defaultValue={String(prefs.name)}
              onKeyDown={event => {
                if (event.nativeEvent.isComposing) return
                if (event.key === 'Escape') event.currentTarget.value = String(prefs.name)
                if (event.key === 'Enter' || event.key === 'Escape') event.currentTarget.blur()
              }}
              onBlur={event => {
                const value = event.target.value.trim()
                const issue = airPlayNameIssue(value)
                if (issue) {
                  event.target.value = String(prefs.name)
                  notify(issue)
                } else {
                  event.target.value = value
                  setPref('name', value)
                }
              }} />
          </Field>
          {toggle('autoStart', '开机时启动 AirView', false)}
          {toggle('tray', '关闭窗口时最小化到系统托盘', preview, preview ? '在后台等待手机连接' : '在托盘图标上右键可完全退出悦投')}
          {toggle('wakeOnPlay', '播放期间阻止电脑休眠', true)}
        </Group>
      </>}
      {category === '投屏与隐私' && <>
        <Group title="投屏接收" icon="cast">
          {toggle('airplay', 'AirPlay', true, 'iPhone、iPad 与 Mac 屏幕镜像和音频')}
          {toggle('dlna', 'DLNA 视频投放', true, '接收兼容应用投放的视频')}
          {preview ? toggle('androidCast', '安卓屏幕镜像', false) :
            <Field title="安卓屏幕镜像" hint="通过 Windows 无线显示器接收支持 Miracast 的设备">
              <Button icon="open_in_new" onClick={() => send('system', {action:'android'})}>系统投影设置</Button>
            </Field>}
          <Field title="局域网连接" hint="手机找不到电脑或连接中断"><Button icon="wifi" onClick={() => open('diagnostics')}>连接诊断</Button></Field>
        </Group>
        <Group title="访问与隐私" icon="shield">
          {select('pairPolicy', '连接验证', ['首次连接时验证', '每次连接时验证', '仅允许已配对设备'],
            preview ? undefined : '更改后会停止当前接收，请到「无线投屏」重新开启')}
          {toggle('discovery', '在局域网内可被发现', true)}
          {toggle('private', '无痕观看', false, '不记录新的观看历史和播放进度')}
          {toggle('hideNotifications', '镜像前提醒开启专注模式', true, '减少手机通知出现在电脑屏幕上的机会')}
          {usage && <Field title="匿名使用统计" hint={`${usageScope}关闭后停止发送，并清除本地随机标识。`}>
            <Toggle label="匿名使用统计" checked={usage.choice === 'enabled'} onChange={usage.setEnabled} />
          </Field>}
        </Group>
      </>}
      {category === '画面' && <>
        {!preview && <Group title="AirPlay 屏幕镜像" icon="airplay">
          <Field title="观影模式" hint={prefs.viewPolicy === 'window' ? '窗口跟随横竖屏调整大小，双击画面可手动全屏'
            : prefs.viewPolicy === 'landscape' ? '手机切到横屏就全屏，回到竖屏时还原窗口'
            : '识别到横向视频后自动全屏，回到竖屏时还原窗口'}>
            <MirrorChoice setting="viewPolicy" />
          </Field>
          <Field title="镜像画幅" hint={prefs.mirrorRatio === 'original' ? '保留手机传来的完整画面和黑边'
            : prefs.mirrorRatio === 'fill' ? '按比例放大到铺满窗口，画面边缘可能被裁掉'
            : '自动识别视频黑边，尽量保留字幕'}>
            <MirrorChoice setting="mirrorRatio" />
          </Field>
          {toggle('mirrorMinimize', '全屏观影时最小化主窗口', true, '退出全屏后还原主窗口')}
          {toggle('holdEpisodes', '换集时保持全屏', true, '短暂黑屏或加载时保持当前画幅')}
          {toggle('hardware', 'GPU 硬件解码', true, nextStart)}
        </Group>}
        <Group title="播放与画幅" icon="movie">
          {preview && select('quality', '播放偏好', ['自动平衡', '画质优先', '流畅优先', '低延迟'])}
          {select('ratio', '画面比例', ['自适应', '原始比例', '填满屏幕', '智能裁边', '自定义'],
            preview ? '选择智能裁边可自动去除画面黑边' : '智能裁边会等比例放大画面，裁去超出窗口的部分')}
          {preview ? <>
            {toggle('preserveCaptions', '裁剪黑边时保留字幕', true)}
            {toggle('autoFull', '手机横屏时自动全屏', true)}
          </> : <>
            {prefs.ratio === '自定义' && range('zoom', '画面缩放', 50, 200, 1, '%', undefined, 100)}
            {range('opacity', '悬浮小窗不透明度', 30, 100, 1, '%', '同时应用于投屏和本地播放器的小窗', 100)}
          </>}
        </Group>
        <Group title={preview ? '解码与增强' : '播放器画面'} icon="tune">
          {preview ? <>
            {toggle('hardware', 'GPU 硬件解码', true, '优先使用显卡解码支持的视频格式')}
            {range('sharpness', '画面锐化', 0, 100, 1, '%')}
            {select('denoise', '降噪强度', ['关闭', '低', '中', '高'])}
            {toggle('superResolution', '视频超分辨率', false, '仅适用于支持的显卡和视频源')}
          </> : <>
            {range('brightness', '亮度', 20, 150, 1, '%', undefined, 100)}
            {range('contrast', '对比度', 0, 150, 1, '%', undefined, 100)}
            {range('color', '饱和度', 0, 180, 1, '%', undefined, 100)}
            <div className="config-footer"><Button kind="ghost" icon="replay" onClick={() => {
              setPref('ratio', '自适应')
              for (const key of ['zoom', 'opacity', 'brightness', 'contrast', 'color']) setPref(key, 100)
            }}>恢复默认画面</Button></div>
          </>}
        </Group>
      </>}
      {category === '声音与字幕' && <>
        <Group title="声音输出" icon="volume_up">
          {preview ? <>
            {select('audio', '输出设备', ['系统默认', '扬声器', '耳机', '显示器音频'])}
            {range('audioDelay', '音画同步', -1000, 1000, 10, ' ms', '负值提前声音，正值延后声音')}
            {toggle('voice', '人声增强', false, '突出对白，减轻背景声干扰')}
            {toggle('nightVolume', '夜间音量均衡', false, '缩小对白与响亮音效之间的音量差')}
          </> : <><OutputDevice />{range('volume', '播放器音量', 0, 100, 1, '%', undefined, 60)}</>}
        </Group>
        {!preview && <Group title="本地文件音效" icon="headphones">
          {canProcessAudio ? <>
            {toggle('voice', '人声增强', false, '突出对白频段，适用于电脑、家庭 NAS 和已接收的文件')}
            {toggle('nightVolume', '夜间音量均衡', false, '缩小对白和响亮音效的音量差')}
            {range('audioDelay', '音频延迟', 0, 1000, 10, ' ms', '声音比画面早时调高，设为 0 关闭延迟')}
          </> : <Field title="此设备暂不支持本地音效" hint="使用原声播放"> </Field>}
        </Group>}
        <Group title="字幕样式" icon="subtitles">
          {toggle('subtitle', '默认显示字幕', true)}
          {range('subtitleSize', '字幕字号', 12, 48, 1, ' px')}
          {select('subtitleColor', '颜色', ['白色', '暖黄', '浅青'])}
          {!preview && range('captionOffset', '字幕延迟', -5, 5, .1, ' 秒', '负值提前，正值延后')}
          {toggle('subtitleMatch', '自动加载同名外挂字幕', true)}
        </Group>
      </>}
      {category === '自动化' && <>
        <Group title="连续播放" icon="playlist_play">
          {toggle('resume', '从上次观看位置继续', true)}
          {toggle('autoNext', '自动播放下一集', true)}
          {range(preview ? 'introSkip' : 'skipIntro', '跳过片头', 0, 180, 5, ' 秒', preview ? undefined : '从下次打开视频开始生效')}
          {range(preview ? 'endSkip' : 'skipOutro', '跳过片尾', 0, 180, 5, ' 秒')}
        </Group>
        <Group title="晚安模式" icon="bedtime">
          <Field title="晚安定时"><Button icon="timer" onClick={() => open('timer')}>{String(prefs.timer ?? '关闭')}</Button></Field>
          {select('sleepAction', '定时结束后', ['停止播放', '断开投屏', '关闭显示器', '电脑休眠'], preview ? undefined : '用于下次设置电脑定时；手机定时只会停止播放')}
          {toggle('fadeOut', '最后 5 分钟逐渐降低音量', true)}
        </Group>
      </>}
      {category === '快捷键' && <>{!preview && <MirrorHotkeys />}<Hotkeys /></>}
      {category === '关于' && <About />}
    </div>
  </div>
}

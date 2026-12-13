import { version } from '../package.json'

export function appInfo(preview: boolean) {
  return {
    title: preview ? '关于此预览' : '关于悦投',
    badge: preview ? '界面预览' : `v${version}`,
    edition: `${preview ? 'V3.0 网页预览' : 'Windows 桌面版'} · ${version}`,
    description: preview ? '网页只演示界面，使用示例数据，无法连接设备或传输文件。'
      : '在「无线投屏」中接收 AirPlay 镜像、声音和兼容的 DLNA 视频。手机扫码后可遥控电脑、传片或发送链接。',
  }
}

export const media = [
  {title:'星际远航', type:'电影', genre:'科幻', length:8621, at:3248, year:2025, origin:'本地', focus:30},
  {title:'一路向西 · 穿越峡谷', type:'纪录片', genre:'旅行', length:2810, at:1207, year:2026, origin:'家庭 NAS', focus:68, episodes:6},
  {title:'夏日回声', type:'电影', genre:'动画', length:6113, at:4932, year:2024, origin:'手机传片', focus:60},
  {title:'万物生境', type:'纪录片', genre:'自然', length:3116, at:714, year:2025, origin:'家庭 NAS', focus:34, episodes:8},
  {title:'长安夜行录', type:'剧集', genre:'悬疑', length:2723, at:2176, year:2026, origin:'本地', focus:43, episodes:24},
  {title:'深蓝之下', type:'纪录片', genre:'海洋', length:3099, at:1040, year:2025, origin:'家庭 NAS', focus:32, episodes:6},
  {title:'雨夜来信', type:'电影', genre:'悬疑', length:7322, at:0, year:2024, origin:'手机传片', focus:57},
  {title:'在日落之前', type:'剧集', genre:'爱情', length:2618, at:0, year:2025, origin:'本地', focus:29, episodes:12},
  {title:'向雪山出发', type:'纪录片', genre:'户外', length:4132, at:0, year:2026, origin:'本地', focus:46},
  {title:'落日现场', type:'音乐', genre:'演唱会', length:6131, at:0, year:2026, origin:'手机传片', focus:34},
  {title:'巅峰对决', type:'直播', genre:'体育', length:7200, at:0, year:2026, origin:'视频投放', focus:29},
  {title:'寻味之旅', type:'纪录片', genre:'美食', length:2016, at:0, year:2026, origin:'家庭 NAS', focus:55, episodes:10},
].map((m,id)=>({...m,id}))

export const pages = {
  home: '首页', cast: '无线投屏', player: '播放器', remote: '手机遥控',
  library: '影音库', history: '观看历史', favorites: '我的收藏', transfer: '文件传输', settings: '设置',
  search:'搜索结果', phone:'遥控器',
}
export const dialogTitles = {
  guide:'连接指南', rename:'修改设备名称', diagnostics:'连接诊断', sources:'媒体来源',
  file:'打开本地视频', link:'链接播放', preview:'关于此预览', clear:'清空观看历史？',
  detail:'影片详情', timer:'晚安定时', help:'使用帮助',
}
export type Page = keyof typeof pages
export type Modal = keyof typeof dialogTitles | null
export type Mode = 'local'|'cast'|'mirror'|'audio'|'live'
export type Value = boolean | string | number
export type WindowCommand = 'pin'|'drag'|'maximize'|'minimize'|'close'|'mini'|'fullscreen'
export type WindowState = {pinned:boolean;mini:boolean;fullscreen:boolean;maximized:boolean}
export function clock(seconds:number) {
  const s=Math.max(0, Math.floor(seconds))
  return [Math.floor(s/3600), Math.floor(s/60)%60, s%60].slice(s<3600 ? 1 : 0).map(n=>String(n).padStart(2,'0')).join(':')
}

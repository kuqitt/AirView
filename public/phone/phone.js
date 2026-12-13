(() => {
  'use strict'
  const $ = id => document.getElementById(id)
  const headers = {'X-AirView': '1'}
  const [tab, invitation] = location.hash.slice(1).split('/')
  if (location.hash) history.replaceState(null, '', location.pathname)
  let state = 'guest', pollTimer, toastTimer, refreshAt = 0, generation = 0, tabName = '', offline = false
  let filesKey = '', queueKey = '', previousVolume = 60, activeUpload, nextUpload = 0, page = -1
  const uploads = []
  const dragging = new Set()

  function notice(message) {
    clearTimeout(toastTimer)
    $('notice').textContent = message
    $('notice').hidden = false
    toastTimer = setTimeout(() => { $('notice').hidden = true }, 3800)
  }
  function showTab(name) {
    tabName = name
    for (const button of document.querySelectorAll('[data-tab]')) {
      const current = name === button.dataset.tab
      $(button.dataset.tab).hidden = !current
      if (current) button.setAttribute('aria-current', 'page')
      else button.removeAttribute('aria-current')
    }
    scrollTo(0, 0)
  }
  for (const button of document.querySelectorAll('[data-tab]')) button.onclick = () => showTab(button.dataset.tab)
  showTab(tab === 'transfer' ? 'transfer' : 'remote')

  function display(next) {
    state = next.state
    $('pair').hidden = state !== 'guest'
    $('waiting').hidden = state !== 'waiting'
    $('hub').hidden = $('leave').hidden = state !== 'connected'
    $('device').textContent = state === 'connected' ? `已连接 · ${next.name}` : '手机遥控与传片'
    if (state === 'waiting') $('match').textContent = next.check
    if (state === 'connected') {
      renderPlayback(next.deck)
      renderFiles(next.files)
    } else if (state === 'guest') {
      generation++
      clearTimeout(pollTimer)
      if (activeUpload) activeUpload.abort()
      uploads.length = 0
      nextUpload = 0
      $('uploads').replaceChildren()
      $('url').value = $('code').value = ''
      page = -1
      delete headers['X-AirView-Page']
      queueKey = filesKey = ''
    }
  }
  async function request(route, body) {
    const controller = new AbortController()
    const timeout = setTimeout(() => controller.abort(), 8500)
    try {
      const response = await fetch('/airview/' + route, {
        method: body ? 'POST' : 'GET', headers: body ? {...headers, 'Content-Type':'application/json'} : headers,
        body: body ? JSON.stringify(body) : undefined, signal: controller.signal, cache: 'no-store',
      })
      const data = await response.json()
      if (data.error) throw new Error(data.error)
      return data
    } catch (error) {
      if (error instanceof TypeError || error.name === 'AbortError') throw new Error('电脑连接中断，请检查 Wi-Fi 和电脑端是否开启。')
      throw error
    } finally { clearTimeout(timeout) }
  }
  function schedule(ms) {
    clearTimeout(pollTimer)
    if (state !== 'guest') pollTimer = setTimeout(sync, ms)
  }
  async function sync(first = false) {
    const start = ++generation
    try {
      const data = await request('state')
      if (start !== generation) return
      offline = false
      if (data.state === 'guest') {
        if (first && invitation) return join(invitation)
        if (state !== 'guest') notice(state === 'waiting' ? '连接未通过或已超时。' : '连接已结束。')
      }
      if (Date.now() >= refreshAt || data.state !== state) display(data)
    } catch (error) {
      if (start !== generation) return
      if (!offline) notice(error.message)
      offline = true
      $('device').textContent = '连接中断 · 正在重试'
    } finally {
      if (start === generation) schedule(document.hidden ? 6000 : offline ? 2500 : 1000)
    }
  }
  document.addEventListener('visibilitychange', () => { if (!document.hidden) schedule(0) })
  async function join(code) {
    const button = $('join').querySelector('button')
    button.disabled = true
    ++generation
    try {
      const result = await request('pair', {code})
      display(result)
      schedule(600)
    } catch (error) { notice(error.message) }
    finally { button.disabled = false }
  }
  $('join').onsubmit = event => { event.preventDefault(); join($('code').value) }
  $('leave').onclick = $('withdraw').onclick = async () => {
    ++generation
    try { await request('leave', {}) }
    catch { notice('电脑暂时无法连接，请在电脑上结束配对。') }
    display({state:'guest'})
  }
  async function control(action, value, url, revision) {
    refreshAt = Date.now() + 400
    try {
      const result = await request('control', {action, value, url, revision})
      if (result.state) display(result)
      return result.ok
    } catch (error) { notice(error.message) }
    finally { schedule(420) }
  }
  function time(seconds) {
    const n = Math.max(0, Math.floor(seconds || 0))
    const hours = Math.floor(n / 3600), minutes = Math.floor(n / 60) % 60
    return `${hours ? hours + ':' : ''}${String(minutes).padStart(hours ? 2 : 1, '0')}:${String(n % 60).padStart(2, '0')}`
  }
  function renderPlayback(deck) {
    if (!deck) return
    const {title, queue, index, paused, position, duration, volume, speed, deadline, count, pages, offset, revision} = deck
    $('title').textContent = title || '还没有播放内容'
    $('status').textContent = !title ? '等待播放' : paused ? '已暂停' : '正在播放'
    if (!dragging.has('position')) {
      $('position').max = duration || 1
      $('position').value = position
      $('elapsed').textContent = time(position)
      $('duration').textContent = duration ? time(duration) : '–:––'
    }
    $('position').disabled = !duration
    for (const button of document.querySelectorAll('[data-control]')) {
      const action = button.dataset.control
      button.disabled = ['back','forward'].includes(action) ? !duration : action === 'toggle' ? !title && !count
        : action === 'previous' ? index < 1 : index + 1 >= count
    }
    $('play').src = `../icons/${paused ? 'play_arrow' : 'pause'}.png`
    $('play').parentElement.setAttribute('aria-label', paused ? '播放' : '暂停')
    if (!dragging.has('volume')) {
      $('volume').value = volume
      $('level').textContent = `${volume}%`
      $('mute').firstElementChild.src = `../lucide/${volume ? 'volume_up' : 'volume_off'}.png`
      $('mute').setAttribute('aria-label', volume ? '静音' : '取消静音')
    }
    $('speed').value = speed
    const left = Math.max(0, Math.ceil((deadline - Date.now()) / 60000))
    if (left) {
      if (!$('remain')) {
        const option = new Option('', 'remain')
        option.id = 'remain'; option.disabled = true
        $('timer').add(option)
      }
      $('remain').textContent = `余 ${left} 分`
    } else $('remain')?.remove()
    $('timer').value = left ? 'remain' : '0'
    const key = JSON.stringify([queue, index, offset, revision])
    if (key === queueKey) return
    queueKey = key
    page = deck.page
    $('count').textContent = count ? `${count} 项` : ''
    $('pages').hidden = pages < 2
    $('pageNumber').textContent = `${page + 1} / ${pages}`
    $('prevPage').disabled = page === 0
    $('nextPage').disabled = page + 1 >= pages
    $('queue').replaceChildren()
    if (!queue.length) empty('queue', '请在电脑上添加视频，或从手机传片。')
    queue.forEach((name, i) => {
      const button = document.createElement('button')
      button.className = 'item'
      button.setAttribute('aria-current', String(index === offset + i))
      const number = document.createElement('span')
      number.className = 'index'; number.textContent = offset + i + 1
      const text = document.createElement('b')
      text.className = 'grow'; text.textContent = name
      button.append(number, text)
      button.onclick = () => control('play', offset + i, undefined, revision)
      $('queue').append(button)
    })
  }
  function changePage(delta) {
    headers['X-AirView-Page'] = String(page + delta)
    refreshAt = 0
    sync()
  }
  $('prevPage').onclick = () => changePage(-1)
  $('nextPage').onclick = () => changePage(1)
  for (const button of document.querySelectorAll('[data-control]')) button.onclick = () => control(button.dataset.control)
  for (const id of ['volume', 'position']) {
    const slider = $(id)
    slider.onpointerdown = () => dragging.add(id)
    slider.onpointerup = slider.onpointercancel = slider.onblur = () => dragging.delete(id)
    slider.oninput = () => {
      if (id === 'volume') $('level').textContent = `${slider.value}%`
      else $('elapsed').textContent = time(slider.value)
    }
    slider.onchange = () => { dragging.delete(id); control(id === 'volume' ? id : 'seek', slider.valueAsNumber) }
  }
  $('mute').onclick = () => {
    const volume = $('volume').valueAsNumber
    if (volume) previousVolume = volume
    control('volume', volume ? 0 : previousVolume)
  }
  for (const id of ['speed','timer']) $(id).onchange = () => control(id, Number($(id).value))
  $('share').onsubmit = async event => {
    event.preventDefault()
    const button = $('share').querySelector('button')
    button.disabled = true
    const url = $('url').value.match(/https?:\/\/[^\s<>"“”【】《》]+/i)?.[0].replace(/[，。；！、）]+$/, '')
    if (!url) return notice('请粘贴包含 http:// 或 https:// 的分享链接。')
    if (await control('link', undefined, url)) {
      $('url').value = ''
      notice('已发送，请在电脑上确认。')
    }
    button.disabled = false
  }

  function empty(id, text) {
    const p = document.createElement('p')
    p.textContent = text; $(id).append(p)
  }
  function size(bytes) {
    return bytes < 1048576 ? `${Math.ceil(bytes / 1024)} KB` : bytes < 1073741824 ? `${(bytes / 1048576).toFixed(1)} MB` : `${(bytes / 1073741824).toFixed(2)} GB`
  }
  function row(parent, file) {
    const box = document.createElement('div'), text = document.createElement('div')
    const name = document.createElement('b'), note = document.createElement('small')
    box.className = 'item'; text.className = 'grow'; name.textContent = file.name
    text.append(name, note); box.append(text); $(parent).append(box)
    return {box, text, note}
  }
  function renderFiles(files) {
    const key = JSON.stringify(files)
    if (filesKey === key) return
    if (filesKey && files.length > JSON.parse(filesKey).length && tabName !== 'transfer') notice('电脑发来了文件，请到「传片」下载。')
    filesKey = key
    $('downloads').replaceChildren()
    if (!files.length) empty('downloads', '在电脑的「文件传输」页选择影音文件。')
    for (const file of files) {
      const {box, note} = row('downloads', file)
      const label = {done:'已发送', failed:'已中断', running:`发送中 ${Math.floor(file.bytes / file.size * 100)}%`}[file.state]
      note.textContent = size(file.size) + (label ? ` · ${label}` : '')
      if (file.state === 'running') continue
      const link = document.createElement('a')
      link.href = `/airview/download/${file.id}`; link.download = file.name
      link.textContent = file.state === 'done' ? '再次下载' : '下载'
      box.append(link)
    }
  }
  function sendNext() {
    if (activeUpload || state !== 'connected') return
    while (nextUpload < uploads.length && !uploads[nextUpload].file) nextUpload++
    if (nextUpload >= uploads.length) return
    const job = uploads[nextUpload++], {file, note, progress} = job
    const xhr = activeUpload = new XMLHttpRequest()
    job.xhr = xhr
    xhr.open('POST', '/airview/upload')
    xhr.setRequestHeader('X-AirView', '1')
    xhr.setRequestHeader('X-File-Name', encodeURIComponent(file.name))
    xhr.responseType = 'json'
    progress.hidden = false
    note.textContent = '开始传输…'
    xhr.upload.onprogress = event => {
      progress.value = event.loaded
      note.textContent = event.loaded >= file.size ? '电脑正在保存…' : `${size(event.loaded)} / ${size(file.size)}`
    }
    xhr.onload = () => {
      note.textContent = xhr.response?.ok ? `已保存 · ${size(file.size)}` : xhr.response?.error || '传输未完成，请重新连接。'
    }
    xhr.onerror = () => { note.textContent = '传输中断，请重新选择。' }
    xhr.onabort = () => { note.textContent = '已取消' }
    xhr.onloadend = () => {
      job.xhr = activeUpload = job.file = null
      job.cancel.remove(); progress.remove()
      sendNext()
    }
    xhr.send(file)
  }
  $('select').onclick = () => $('picker').click()
  $('picker').onchange = () => {
    for (const file of $('picker').files) {
      const {box, text, note} = row('uploads', file)
      const cancel = document.createElement('button'), progress = document.createElement('progress')
      note.textContent = `${size(file.size)} · 等待发送`
      cancel.textContent = '取消'; progress.max = file.size; progress.value = 0; progress.hidden = true
      text.append(progress); box.append(cancel)
      const job = {file, note, progress, cancel}
      uploads.push(job)
      cancel.onclick = () => {
        if (job.xhr) job.xhr.abort()
        else { job.file = null; note.textContent = '已取消'; cancel.remove() }
      }
    }
    $('picker').value = ''
    sendNext()
  }
  sync(true)
})()

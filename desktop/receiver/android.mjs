// SPDX-License-Identifier: GPL-3.0-or-later
// Build the pipe-only Android decoder next to the bundled GStreamer runtime.
import {execFile} from 'node:child_process'
import {copyFile, mkdir, mkdtemp, readFile, readdir, rmdir, unlink, writeFile} from 'node:fs/promises'
import {existsSync} from 'node:fs'
import {promisify} from 'node:util'
import {fileURLToPath} from 'node:url'
import path from 'node:path'
import {cache, here, prefix, prepare} from './fetch.mjs'

const run = promisify(execFile)
const standalone = existsSync(path.join(here, 'airview.json'))
const project = path.resolve(here, '../..')

export async function buildAndroid(dest) {
  await prepare()
  const work = await mkdtemp(path.join(cache, 'android-'))
  const bin = path.join(prefix, 'bin')
  const options = {cwd: work, windowsHide: true, env: {...process.env, PATH: bin + ';' + process.env.PATH}}
  const source = path.resolve(dest, 'source')
  const icon = standalone ? path.join(here, 'AirView.ico') : path.join(project, 'public/art/AirView.ico')
  const {version, productName} = JSON.parse(await readFile(standalone ? path.join(here, 'airview.json') : path.join(project, 'package.json'), 'utf8'))
  try {
    // Keep paths passed to MinGW tools relative; the checkout can contain Chinese.
    await copyFile(path.join(here, 'android.c'), path.join(work, 'android.c'))
    await copyFile(icon, path.join(work, 'AirView.ico'))
    const rc = (await readFile(path.join(here, 'AirView.rc'), 'utf8'))
      .replace('AirPlay 接收组件 · 基于 UxPlay', '安卓镜像解码组件')
      .replace('@PRODUCT@.exe', 'AndroidPlayer.exe').replaceAll('@PRODUCT@', productName)
      .replaceAll('@VERSION@', version + '.0').replaceAll('@NUMERIC_VERSION@', version.replaceAll('.', ',') + ',0')
    await writeFile(path.join(work, 'Android.rc'), rc)
    await run(path.join(bin, 'windres.exe'), ['--preprocessor=gcc.exe', '--preprocessor-arg=-E', '--preprocessor-arg=-xc',
      '--codepage=65001', '-i', 'Android.rc', '-O', 'coff', '-o', 'Android.res.o'], options)
    const gccDir = '../ucrt64/lib/gcc/x86_64-w64-mingw32/'
    const [gccVersion] = await readdir(path.resolve(work, gccDir))
    const {stderr} = await run(path.join(bin, 'gcc.exe'), ['-O2', '-Wall', '-Wextra', '-std=gnu11', '-s',
      '-B../ucrt64/lib/', '-B' + gccDir + gccVersion + '/', '-I../ucrt64/include/glib-2.0',
      '-I../ucrt64/lib/glib-2.0/include', '-I../ucrt64/include/gstreamer-1.0', 'android.c', 'Android.res.o',
      '-o', 'AndroidPlayer.exe', '-lgstapp-1.0', '-lgstvideo-1.0', '-lgstreamer-1.0', '-lgobject-2.0', '-lglib-2.0'], options)
    if (stderr) console.warn(stderr.trim())
    await mkdir(source, {recursive: true})
    if (path.resolve(here) !== source) {
      for (const name of ['android.c', 'android.mjs']) await copyFile(path.join(here, name), path.join(source, name))
    }
    await copyFile(path.join(work, 'AndroidPlayer.exe'), path.join(dest, 'AndroidPlayer.exe'))
    console.log('Built AndroidPlayer.exe')
  } finally {
    for (const entry of await readdir(work)) await unlink(path.join(work, entry))
    await rmdir(work)
  }
}

if (process.argv[1] === fileURLToPath(import.meta.url)) {
  await buildAndroid(path.resolve(process.argv[2] || (standalone ? path.join(here, '..') : path.join(project, 'dist/receiver'))))
}

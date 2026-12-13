import {copyFile, mkdir, readFile, readdir, writeFile} from 'node:fs/promises'
import {execFileSync} from 'node:child_process'
import path from 'node:path'
import {cache, prefix, prepare} from './fetch.mjs'

// GStreamer loads these modules by name, outside the executable's DLL imports.
const plugins = [
  'coreelements', 'app', 'typefindfunctions', 'playback', 'autodetect', 'libav',
  'videoparsersbad', 'videoconvertscale', 'videofilter', 'debug', 'd3d11',
  'audioparsers', 'audioconvert', 'audioresample', 'volume', 'level',
  'wasapi', 'wasapi2', 'directsound',
]

// Walk the PE32+ import and delay-import tables. The linker records virtual
// addresses, so map each one back to the containing section's raw file bytes.
async function imports(file) {
  const b = await readFile(file)
  const pe = b.readUInt32LE(0x3c), optional = pe + 24
  if (b.readUInt32LE(pe) !== 0x4550 || b.readUInt16LE(pe + 4) !== 0x8664 || b.readUInt16LE(optional) !== 0x20b)
    throw Error(`Expected x64 PE: ${file}`)
  const sections = optional + b.readUInt16LE(pe + 20)
  const end = sections + 40 * b.readUInt16LE(pe + 6)
  function offset(rva) {
    for (let section = sections; section < end; section += 40) {
      const delta = rva - b.readUInt32LE(section + 12)
      if (delta >= 0 && delta < b.readUInt32LE(section + 16)) return b.readUInt32LE(section + 20) + delta
    }
    throw Error(`Invalid PE section for ${rva} in ${file}`)
  }
  const names = []
  for (const [directory, stride, field] of [[1, 20, 12], [13, 32, 4]]) {
    const table = b.readUInt32LE(optional + 112 + 8 * directory)
    if (!table) continue
    for (let i = offset(table); b.readUInt32LE(i + field); i += stride) {
      const start = offset(b.readUInt32LE(i + field))
      names.push(b.toString('ascii', start, b.indexOf(0, start)).toLowerCase())
    }
  }
  return names
}

export async function bundle(executable, destination, filename) {
  const packages = await prepare()
  const owners = new Map(), texts = new Map(), bundled = new Map()
  for (const [name, pkg] of Object.entries(packages)) {
    const files = (await readFile(path.join(cache, pkg.sha + '.files'), 'utf8')).split(/\r?\n/)
    texts.set(name, files.filter(f => f.startsWith('ucrt64/share/licenses/') && !f.endsWith('/')))
    for (const f of files) {
      if (/^ucrt64\/(bin|lib\/gstreamer-1\.0|libexec\/gstreamer-1\.0)\/[^/]+\.(dll|exe)$/i.test(f))
        owners.set(path.basename(f).toLowerCase(), {name, source: path.join(cache, f)})
    }
  }

  const system = new Set((await readdir(path.join(process.env.SystemRoot, 'System32'))).map(n => n.toLowerCase()))
  const queue = new Map([[filename.toLowerCase(), {source: executable, target: filename}]])
  function enqueue(file, target, parent) {
    if (queue.has(file) || /^(?:api|ext)-ms-/.test(file)) return
    const owner = owners.get(file)
    if (!owner && system.has(file)) return
    if (!owner) throw Error(`Missing ${file} required by ${parent}; add its MSYS2 package to packages.json`)
    queue.set(file, {source: owner.source, target})
    if (!bundled.has(owner.name)) bundled.set(owner.name, [])
    bundled.get(owner.name).push(target)
  }
  enqueue('gst-plugin-scanner.exe', 'gst-plugin-scanner.exe', 'GStreamer')
  for (const plugin of plugins) {
    const dll = `libgst${plugin}.dll`
    enqueue(dll, `plugins/${dll}`, 'UxPlay')
  }
  for (const [file, {source}] of queue) {
    for (const dependency of await imports(source)) enqueue(dependency, dependency, file)
  }
  const licenses = path.join(destination, 'licenses')
  await mkdir(path.join(destination, 'plugins'), {recursive:true})
  await mkdir(licenses, {recursive:true})
  for (const {source, target} of queue.values()) await copyFile(source, path.join(destination, target))
  const manifest = {}
  for (const name of [...bundled.keys()].sort()) {
    const pkg = packages[name]
    // Split packages (e.g. libstdc++ and libgcc) have a shared source name.
    const metadata = execFileSync('tar.exe', ['-xOf', path.join(cache, pkg.file), '.PKGINFO'], {encoding:'utf8', windowsHide:true})
    const base = /^pkgbase = (.+)$/m.exec(metadata)?.[1]
    const version = /^pkgver = (.+)$/m.exec(metadata)?.[1]
    if (!base || !version) throw Error(`Missing source metadata in ${pkg.file}`)
    const sourceUrl = `https://repo.msys2.org/mingw/sources/${base}-${version.replace(/^\d+:/, '')}.src.tar.zst`
    manifest[name] = {version, ...pkg, url: `https://repo.msys2.org/mingw/ucrt64/${pkg.file}`, sourceUrl, files: bundled.get(name).sort()}
    for (const text of texts.get(name)) {
      const target = path.join(licenses, text.slice('ucrt64/share/licenses/'.length))
      await mkdir(path.dirname(target), {recursive:true})
      await copyFile(path.join(cache, text), target)
    }
  }
  // Some packages (notably FFmpeg and GStreamer) use the shared GNU licenses.
  for (const [text, title] of [
    ['binutils/COPYING', 'GPL-2.0'], ['binutils/COPYING3', 'GPL-3.0'],
    ['binutils/COPYING.LIB', 'LGPL-2.0'], ['binutils/COPYING3.LIB', 'LGPL-3.0'],
    ['cairo/COPYING-LGPL-2.1', 'LGPL-2.1'],
  ]) await copyFile(path.join(prefix, 'share/licenses', text), path.join(licenses, title + '.txt'))
  await writeFile(path.join(licenses, 'packages.json'), JSON.stringify(manifest, null, 2) + '\n')
  console.log(`Receiver: ${queue.size} runtime files from UxPlay and ${bundled.size} MSYS2 packages`)
}

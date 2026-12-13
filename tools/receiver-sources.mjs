// Run after npm run desktop on Windows 11. Git for Windows provides gpg/gpgv.
import {execFile} from 'node:child_process'
import {createHash} from 'node:crypto'
import {createReadStream, existsSync} from 'node:fs'
import {mkdir, readFile, rename, stat, writeFile} from 'node:fs/promises'
import path from 'node:path'
import {promisify} from 'node:util'

const root = path.resolve(import.meta.dirname, '..')
const out = path.join(root, '.checks')
const cache = path.join(out, 'receiver-sources')
const readJSON = async file => JSON.parse(await readFile(path.join(root, file), 'utf8'))
const {version} = await readJSON('package.json')
const packages = await readJSON('dist/receiver/licenses/packages.json')
const upstream = 'https://repo.msys2.org/mingw/sources/'
const mirror = 'https://mirrors.tuna.tsinghua.edu.cn/msys2/mingw/sources/'
const keyring = {
  url: 'https://codeload.github.com/msys2/MSYS2-keyring/tar.gz/refs/tags/20261203',
  // msys2/MSYS2-packages: msys2-keyring/PKGBUILD, 1:20261203-1
  sha256: 'd282502300a6acb35f370947a317f790c51915c41489fdc96275df8233bac540',
}
const run = promisify(execFile)
const exec = async (tool, args) => (await run(tool, args, {cwd:cache, windowsHide:true, maxBuffer:8e6})).stdout
function gnu(tool) {
  const file = path.join(process.env.ProgramFiles, 'Git', 'usr', 'bin', tool + '.exe')
  return existsSync(file) ? file : tool + '.exe'
}
async function sha256(file) {
  const hash = createHash('sha256')
  for await (const data of createReadStream(path.resolve(cache, file))) hash.update(data)
  return hash.digest('hex')
}
async function download(file, url) {
  await exec('curl.exe', ['-fsSL', '--proto', '=https', '--connect-timeout', '12', '--max-time', '600',
    '--max-filesize', '1800000000', '--output', file + '.part', url])
  await rename(path.join(cache, file + '.part'), path.join(cache, file))
}

await mkdir(cache, {recursive:true})
const keys = 'msys2-keyring.tar.gz'
if (!existsSync(path.join(cache, keys)) || await sha256(keys) !== keyring.sha256) await download(keys, keyring.url)
if (await sha256(keys) !== keyring.sha256) throw Error('Unrecognized MSYS2 keyring')
await exec('tar.exe', ['-xf', keys, '--strip-components=1', '*/msys2.gpg', '*/msys2-revoked'])
await exec(gnu('gpg'), ['--no-options', '--homedir', '.', '--batch', '--yes', '--dearmor', '--output', 'trusted.gpg', 'msys2.gpg'])
const revoked = new Set((await readFile(path.join(cache, 'msys2-revoked'), 'utf8')).trim().split(/\s+/))

const sources = new Map()
for (const [name, pkg] of Object.entries(packages)) {
  const file = path.basename(pkg.sourceUrl)
  if (pkg.sourceUrl !== upstream + file || !/^mingw-w64-[\w.+~-]+\.src\.tar\.zst$/.test(file) ||
      !file.endsWith(`-${pkg.version}.src.tar.zst`)) throw Error(`Invalid source for ${name}`)
  if (!sources.has(file)) sources.set(file, {file, url:pkg.sourceUrl, packages:[]})
  sources.get(file).packages.push(name)
}
if (!sources.size || !/^\d+\.\d+\.\d+$/.test(version)) throw Error('Invalid receiver build')

async function verifySignature(file) {
  const status = await exec(gnu('gpgv'), ['--homedir', '.', '--status-fd', '1', '--keyring', './trusted.gpg', file + '.sig', file])
  const valid = /^\[GNUPG:\] VALIDSIG (.+)$/m.exec(status)?.[1].trim().split(' ')
  if (!valid || revoked.has(valid[0]) || revoked.has(valid.at(-1))) throw Error(`Untrusted signature for ${file}`)
  return valid[0]
}

async function collect(source) {
  const {file} = source
  // Always reverify cached downloads and mirror responses against the pinned keyring.
  for (const base of [null, mirror, upstream]) {
    try {
      if (base) {
        await download(file + '.sig', base + file + '.sig')
        await download(file, base + file)
      }
      source.signer = await verifySignature(file)
      break
    } catch (error) { if (base === upstream) throw error }
  }
  const meta = await exec('tar.exe', ['-xOf', file, '*/.SRCINFO'])
  const field = key => new RegExp(`^\\s*${key} = (.+)$`, 'm').exec(meta)?.[1]
  const epoch = field('epoch') ? field('epoch') + '~' : ''
  const base = field('pkgbase')
  if (`${base}-${epoch}${field('pkgver')}-${field('pkgrel')}.src.tar.zst` !== file) throw Error(`Version mismatch: ${file}`)
  // Older multi-target source packages record only the default MINGW64 target.
  const names = Array.from(meta.matchAll(/^pkgname = mingw-w64-(?:ucrt-)?x86_64-(.+)$/gm), m => m[1])
  if (!source.packages.every(name => names.includes(name))) throw Error(`Missing split package: ${file}`)
  const entries = (await exec('tar.exe', ['-tf', file])).trim().split(/\r?\n/)
  if (!entries.includes(base + '/PKGBUILD') || !entries.some(name => /\.(tgz|tar\.(gz|xz|bz2|zst|lz)|zip|pack|tbz2|txz|tar)$/i.test(name)))
    throw Error(`Missing build script or source payload: ${file}`)
  source.size = (await stat(path.join(cache, file))).size
  source.sha256 = await sha256(file)
  source.signatureSha256 = await sha256(file + '.sig')
}

const queue = [...sources.values()]
await Promise.all(Array.from({length:4}, async () => {
  while (queue.length) await collect(queue.shift())
}))
console.log(`Verified ${sources.size} signed source archives for ${Object.keys(packages).length} runtime packages`)

const contents = ['README.txt', 'sources.json', 'SHA256SUMS']
const checksums = []
for (const source of sources.values()) {
  contents.push(source.file, source.file + '.sig')
  checksums.push(`${source.sha256}  ${source.file}`, `${source.signatureSha256}  ${source.file}.sig`)
}
const index = {version, keyring, sources:[...sources.values()], packages}
await writeFile(path.join(cache, 'sources.json'), JSON.stringify(index, null, 2) + '\n')
await writeFile(path.join(cache, 'SHA256SUMS'), checksums.join('\n') + '\n')
await writeFile(path.join(cache, 'README.txt'), `AirView ${version} - MSYS2 UCRT64 receiver library sources

The original MSYS2 source packages retain their respective upstream licenses.
sources.json maps the shipped runtime files to their binary and source packages.
Check SHA256SUMS with sha256sum -c SHA256SUMS in an MSYS2 shell. The detached
.sig files can also be verified with the MSYS2 keyring (see sources.json).

Extract a .src.tar.zst with tar -xf, then run makepkg-mingw -s in its PKGBUILD
directory in an MSYS2 UCRT64 shell. Some recipes require additional build tools
or network access. See https://www.msys2.org/wiki/Creating-Packages/ for details.
UxPlay, the AirView patches and receiver build scripts are in receiver/source/
inside the main AirView Windows ZIP. See https://github.com/kuqitt/AirView
`)
const zip = `AirView-${version}-receiver-sources.zip`
const target = path.join(out, zip)
const temp = target + '.part'
await exec('tar.exe', ['-cf', temp, '--format', 'zip', '--options', 'zip:compression=store', ...contents])
const entries = (await exec('tar.exe', ['-tf', temp])).trim().split(/\r?\n/)
if (entries.length !== contents.length || contents.some(file => !entries.includes(file))) throw Error('Incomplete source ZIP')
if ((await stat(temp)).size > 1_800_000_000) throw Error('Source ZIP requires splitting before release')
await rename(temp, target)
const checksum = `${await sha256(target)}  ${zip}`
await writeFile(target + '.sha256', checksum + '\n')
console.log(checksum)

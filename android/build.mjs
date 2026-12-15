// Windows 11 / JDK 21 / Node 24. All SDK and signing material stays out of Git.
import { execFileSync } from 'node:child_process'
import { createHash, randomBytes } from 'node:crypto'
import { copyFileSync, existsSync, lstatSync, mkdirSync, mkdtempSync, readFileSync, readdirSync, renameSync, writeFileSync } from 'node:fs'
import path from 'node:path'

const here = import.meta.dirname
if (process.argv.includes('--release')) throw Error('Use --test to build the local Android app.')
const { version } = JSON.parse(readFileSync(path.join(here, '../package.json'), 'utf8'))
if (!/^(0|[1-9]\d{0,3})(\.(0|[1-9]\d{0,2})){2}$/.test(version)) throw Error('Expected major.minor.patch with minor and patch <= 999')
const [major, minor, patch] = version.split('.').map(Number)
const versionCode = major * 1_000_000 + minor * 1000 + patch
if (versionCode < 1 || versionCode > 2_100_000_000) throw Error('Android versionCode out of range')
const versionName = version + '-debug'
const namespace = 'cc.cooskin.airview'
const packageName = namespace + '.debug'
const sdk = path.resolve(here, '../.checks/android-sdk')
const pub = path.resolve(here, '../public')
const tools = path.join(sdk, 'android-15')
const api = path.join(sdk, 'android-35/android.jar')
const zxing = path.join(sdk, 'core-3.5.3.jar')
const sdkRepo = 'https://dl.google.com/android/repository/'
const files = [
  [sdkRepo + 'platform-35_r02.zip', '0988cacad01b38a18a47bac14a0695f246bc76c1b06c0eeb8eb0dc825ab0c8e0', ['android-35/android.jar']],
  [sdkRepo + 'build-tools_r35_windows.zip', '5753c679a1b90bcf6fbc9945a2ce39dfb9e74f1df0831a1e1866ae5b594326f0', []],
  ['https://repo.maven.apache.org/maven2/com/google/zxing/core/3.5.3/core-3.5.3.jar',
    '8d8064c1636fdaef7189dd9055c7d59950a8940a12f2293956446ec3c109fd82']
]
const hash = file => createHash('sha256').update(readFileSync(file)).digest('hex')
const run = (file, args, cwd = sdk) => execFileSync(file, args, { cwd, windowsHide: true, stdio: 'inherit' })
mkdirSync(sdk, { recursive: true })
for (const [url, digest, members] of files) {
  const file = path.join(sdk, path.basename(url))
  if (!existsSync(file)) run('curl.exe', ['-fsSL', '--retry', '2', '--max-time', '300', '-o', file, url])
  if (hash(file) !== digest) throw Error(`SHA-256 mismatch: remove ${file} and retry`)
  if (members) run('tar.exe', ['-xf', file, ...members])
}

const work = mkdtempSync(path.join(sdk, 'work-'))
const call = (name, ...args) => run(name, args, work)
const tool = (name, ...args) => call(path.join(tools, name + '.exe'), ...args)
const classes = path.join(work, 'classes')
const tests = process.argv.includes('--test')
for (const dir of ['classes', 'dex', 'generated', 'assets', 'res/drawable-nodpi', 'res/drawable-xxhdpi', 'res/values', 'res/layout']) {
  mkdirSync(path.join(work, dir), { recursive: true })
}
for (const folder of ['values', 'layout', 'drawable']) {
  mkdirSync(path.join(work, 'res', folder), { recursive: true })
  for (const file of readdirSync(path.join(here, 'res', folder))) {
    copyFileSync(path.join(here, 'res', folder, file), path.join(work, 'res', folder, file))
  }
}
for (const [src, dest] of [
  ['art/airview.png', 'res/drawable-nodpi/airview.png'],
  ['art/cast-device.png', 'res/drawable-nodpi/devices.png'],
  ['icons/cast_connected.png', 'res/drawable-xxhdpi/casting.png'],
  ['icons/LICENSE.txt', 'assets/Apache-2.0.txt'],
  ['../LICENSE', 'assets/AirView-LICENSE.txt'],
  ['../android/NOTICE.txt', 'assets/NOTICE.txt']
]) copyFileSync(path.join(pub, src), path.join(work, dest))

const sources = dir => readdirSync(dir, { recursive: true }).filter(file => file.endsWith('.java')).map(file => path.join(dir, file))
let manifest = readFileSync(path.join(here, 'AndroidManifest.xml'), 'utf8')
manifest = manifest.replace('android:label="AirView 悦投"', 'android:label="悦投测试版"')
  .replace(/<intent-filter>\s*<action android:name="android.intent.action.VIEW"[\s\S]*?<\/intent-filter>/, '')
if (manifest.includes('android.intent.action.VIEW')) throw Error('Test build must not claim release pairing links')
writeFileSync(path.join(work, 'AndroidManifest.xml'), manifest)
tool('aapt2', 'compile', '--dir', 'res', '--no-crunch', '-o', 'resources.zip')
tool('aapt2', 'link', '-o', 'base.apk', '--manifest', 'AndroidManifest.xml',
  '--rename-manifest-package', packageName, '--custom-package', namespace,
  '--version-code', String(versionCode), '--version-name', versionName,
  '--java', 'generated', '-I', path.relative(work, api), '-A', 'assets', 'resources.zip')
call('javac.exe', '-encoding', 'UTF-8', '--release', '11', '-cp', [api, zxing].join(path.delimiter), '-d', classes,
  ...sources(path.join(here, 'src')), ...sources(path.join(work, 'generated')))
if (tests) {
  const cp = [classes, zxing].join(path.delimiter)
  call('javac.exe', '-encoding', 'UTF-8', '--release', '11', '-cp', cp, '-d', 'checks', ...sources(path.join(here, 'tests')))
  call('java.exe', '-cp', cp + path.delimiter + 'checks', 'cc.cooskin.airview.SenderTest')
}
call('jar.exe', '--create', '--file', 'app.jar', '-C', 'classes', '.')
call('java.exe', '-cp', path.join(tools, 'lib/d8.jar'), 'com.android.tools.r8.D8', '--min-api', '29',
  '--lib', api, '--output', 'dex', 'app.jar', zxing)
call('jar.exe', '--update', '--file', 'base.apk', '-C', 'dex', 'classes.dex')
tool('zipalign', '-f', '4', 'base.apk', 'aligned.apk')

// Only local test builds may create a signing identity automatically.
const { key, pass, alias } = { key: path.join(sdk, 'test.p12'), pass: path.join(sdk, 'test-password'), alias: 'airview-test' }
if (!existsSync(key)) {
  writeFileSync(pass, randomBytes(32).toString('hex'), { mode: 0o600 })
  call('keytool.exe', '-genkeypair', '-keystore', key, '-storepass:file', pass, '-alias', 'airview-test', '-keyalg', 'RSA',
    '-keysize', '3072', '-validity', '3650', '-dname', 'CN=AirView local test')
}
const signer = ['-jar', path.join(tools, 'lib/apksigner.jar')]
call('java.exe', ...signer, 'sign', '--ks', key, '--ks-key-alias', alias, '--ks-pass', 'file:' + pass,
  '--v4-signing-enabled', 'false', '--out', 'signed.apk', 'aligned.apk')
const capture = (name, args) => execFileSync(name, args, { cwd: work, windowsHide: true, encoding: 'utf8' })
const verified = capture('java.exe', [...signer, 'verify', '--verbose', '--print-certs', 'signed.apk'])
const digest = verified.match(/^Signer #1 certificate SHA-256 digest: ([0-9a-f]{64})$/m)?.[1]
if (!digest || !/^Number of signers: 1$/m.test(verified) || !/^Verified using v3 scheme .*: true$/m.test(verified)) throw Error('Unexpected Android signature or signing identity')
const metadata = capture(path.join(tools, 'aapt2.exe'), ['dump', 'badging', 'signed.apk'])
if (!metadata.startsWith(`package: name='${packageName}' versionCode='${versionCode}' versionName='${versionName}'`) ||
    !metadata.includes(`launchable-activity: name='${namespace}.MainActivity'`) || metadata.includes('application-debuggable'))
  throw Error('Unexpected Android package, version, launcher or debuggable flag')
console.log(`Verified ${packageName} ${versionName} (${versionCode}), APK v3 certificate SHA-256 ${digest}`)
tool('zipalign', '-c', '4', 'signed.apk')
const apk = path.join(here, 'dist', 'AirView-Android-debug.apk')
mkdirSync(path.dirname(apk), { recursive: true })
copyFileSync(path.join(work, 'signed.apk'), apk)
if (hash(apk) !== hash(path.join(work, 'signed.apk'))) throw Error('Android APK integrity check failed')
writeFileSync(apk + '.sha256', `${hash(apk)}  ${path.basename(apk)}\n`)
console.log('Android test build:', apk)
if (process.argv.includes('--local')) {
  const dist = path.resolve(here, '../dist'), phone = path.join(dist, 'phone')
  if (!lstatSync(dist, { throwIfNoEntry: false })?.isDirectory() ||
      !lstatSync(phone, { throwIfNoEntry: false })?.isDirectory() ||
      !lstatSync(path.join(phone, 'index.html'), { throwIfNoEntry: false })?.isFile()) {
    throw Error('Missing local dist/phone/index.html. Build the Windows client first.')
  }
  const dest = path.join(phone, 'AirView-Android.apk')
  const stage = path.join(work, 'local.apk')
  copyFileSync(apk, stage)
  if (hash(stage) !== hash(path.join(work, 'signed.apk'))) throw Error('Local APK integrity check failed')
  renameSync(stage, dest)
  console.log('Local Windows testing:', dest)
}

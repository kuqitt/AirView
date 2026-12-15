import { build, context } from 'esbuild'
import { cp, mkdir, readFile, writeFile } from 'node:fs/promises'
import path from 'node:path'

const watching = process.argv.includes('--watch')
const dist = process.argv.find(arg => arg.startsWith('--out='))?.slice(6) || 'dist'
await mkdir(dist, {recursive:true})
await cp('public', dist, {recursive:true})
const notices = await Promise.all(['react', 'react-dom', 'scheduler', 'hls.js', 'qrcode', 'dijkstrajs'].map(async name => {
  const license=name==='qrcode'?'license':name==='dijkstrajs'?'LICENSE.md':'LICENSE'
  return `${name}\n${await readFile(`node_modules/${name}/${license}`, 'utf8')}`
}))
await writeFile(path.join(dist, 'ThirdPartyNotices.txt'), notices.join('\n\n'))
const options = {
  entryPoints: ['src/main.tsx'], bundle: true, minify: !watching, target: 'chrome120',
  define: { 'process.env.NODE_ENV': watching ? '"development"' : '"production"' },
  outfile: path.join(dist, 'airview.js'), logLevel: 'info',
}
if (watching) await (await context(options)).watch()
else await build(options)

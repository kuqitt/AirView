import path from 'node:path'
import {build} from '../desktop/receiver/compile.mjs'
import {buildAndroid} from '../desktop/receiver/android.mjs'

// The two players share one GStreamer runtime and one source directory.
const output = process.argv.find(arg => arg.startsWith('--out='))?.slice(6) || 'dist'
const receiver = path.resolve(output, 'receiver')
await build(receiver)
await buildAndroid(receiver)

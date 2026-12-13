import {useEffect, useRef} from 'react'

interface Bridge extends EventTarget { postMessage:(message:string)=>void }
export const bridge=(window as Window & {chrome?:{webview?:Bridge}}).chrome?.webview

export function send(channel:string,payload:object) {
  bridge?.postMessage(channel+':'+JSON.stringify(payload))
}

export function useNative<T=any>(type:string,callback:(value:T)=>void) {
  const latest=useRef(callback)
  latest.current=callback
  useEffect(()=>{
    function receive(event:Event) {
      const msg=(event as MessageEvent).data
      if(msg?.type===type)latest.current(msg.value)
    }
    bridge?.addEventListener('message',receive)
    return ()=>bridge?.removeEventListener('message',receive)
  },[type])
}

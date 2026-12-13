import { defineConfig } from 'vite';
import react from '@vitejs/plugin-react';
export default defineConfig({
 plugins: [react(),{
  name:'private-offline-shell',
  generateBundle(_options,bundle){
   const assets=['/','/icon.svg','/manifest.webmanifest',...Object.keys(bundle).filter(p=>p.endsWith('.js')||p.endsWith('.css')).map(p=>'/'+p)];
   const version=Object.keys(bundle).sort().join(':');
   const source=`const CACHE='shell-'+${JSON.stringify(version)};
const ASSETS=${JSON.stringify(assets)};
self.addEventListener('install',e=>{e.waitUntil(caches.open(CACHE).then(c=>c.addAll(ASSETS)));self.skipWaiting()});
self.addEventListener('activate',e=>e.waitUntil(caches.keys().then(keys=>Promise.all(keys.filter(k=>k!==CACHE).map(k=>caches.delete(k)))).then(()=>self.clients.claim())));
self.addEventListener('fetch',e=>{
 const u=new URL(e.request.url);
 if(u.origin!==location.origin||u.pathname.startsWith('/api/')||e.request.method!=='GET')return;
 if(e.request.mode==='navigate'){e.respondWith(fetch(e.request).catch(()=>caches.match('/')));return}
 if(ASSETS.includes(u.pathname))e.respondWith(caches.match(e.request).then(hit=>hit||fetch(e.request)));
});`;
   this.emitFile({type:'asset',fileName:'sw.js',source});
  }
 }],
 server:{proxy:{'/api':'http://localhost:5080'}}
});

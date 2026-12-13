import test from 'node:test';
import assert from 'node:assert/strict';
import {deflateSync} from 'node:zlib';

const base=process.env.API_URL??'http://127.0.0.1:5080/api/v1';
assert.match(base,/^http:\/\/(localhost|127\.0\.0\.1):\d+\/api\/v1$/,'Only local development API is allowed');
const suffix=Date.now().toString().slice(-8);
function client(){
 let cookie='',csrf='';
 return {async call(path,method='GET',body,key,omitCsrf=false){
  const headers={Cookie:cookie,'X-CSRF-Token':omitCsrf?'':csrf};
  if(key)headers['Idempotency-Key']=key;
  if(body && !(body instanceof FormData))headers['Content-Type']='application/json';
  const r=await fetch(base+path,{method,headers,body:body instanceof FormData?body:body?JSON.stringify(body):undefined});
  const session=r.headers.getSetCookie().find(c=>c.startsWith('session='));
  if(session)cookie=session.split(';')[0];
  const data=r.status===204?null:await r.json();
  if(data?.csrf)csrf=data.csrf;
  return {status:r.status,data};
 },get csrf(){return csrf}};
}
async function register(c,n,birth='2000-01-01'){
 const phone='+155'+suffix+n;
 const sent=await c.call('/auth/code','POST',{phone});assert.equal(sent.status,200);assert.ok(sent.data.development_code,'Requires Development OTP; never use production');
 const signed=await c.call('/auth/verify','POST',{phone,code:sent.data.development_code,birth,alias:'TEST ONLY '+suffix+n,accepted:true,termsVersion:'2026-11-24'});
 assert.equal(signed.status,200,JSON.stringify(signed.data));
 const me=await c.call('/me');assert.equal(me.status,200);
 return me.data;
}
function crc32(buffer){let crc=0xffffffff;for(const b of buffer){crc^=b;for(let i=0;i<8;i++)crc=(crc>>>1)^((crc&1)?0xedb88320:0)}return (crc^0xffffffff)>>>0}
function chunk(name,body){const type=Buffer.from(name),data=Buffer.concat([type,body]),len=Buffer.alloc(4),crc=Buffer.alloc(4);len.writeUInt32BE(body.length);crc.writeUInt32BE(crc32(data));return Buffer.concat([len,data,crc])}
function png(width=600,height=600){const ihdr=Buffer.alloc(13);ihdr.writeUInt32BE(width);ihdr.writeUInt32BE(height,4);ihdr[8]=8;ihdr[9]=2;const rows=Buffer.alloc((width*3+1)*height,220);for(let y=0;y<height;y++)rows[y*(width*3+1)]=0;return Buffer.concat([Buffer.from([137,80,78,71,13,10,26,10]),chunk('IHDR',ihdr),chunk('IDAT',deflateSync(rows)),chunk('IEND',Buffer.alloc(0))])}
function upload(bytes,type='image/png'){const f=new FormData();f.append('file',new Blob([bytes],{type}),'synthetic-test.png');f.append('own_photo','true');return f}
test('local API access, OTP, age, upload, deduplication, privacy and deletion',async()=>{
 const guest=client(),adult=client(),teen=client();
 assert.equal((await guest.call('/me')).status,401);
 assert.equal((await guest.call('/feed')).status,401);
 const config=await guest.call('/config');assert.equal(config.status,200);assert.equal(config.data.development,true);
 let a,t;
 try{
  a=await register(adult,'1');assert.equal(a.publicAllowed,true);
  const today=new Date();const birth=new Date(today.getFullYear()-17,today.getMonth(),today.getDate()).toISOString().slice(0,10);
  assert.equal((await adult.call('/me','PATCH',{alias:'TEST ONLY changed'},undefined,true)).status,403);
  t=await register(teen,'2',birth);assert.equal(t.publicAllowed,false);
  assert.equal((await teen.call('/feed')).status,403);
  assert.equal((await teen.call('/seasons/current/ranking')).status,403);
  const noCsrf=await fetch(base+'/me',{method:'PATCH',headers:{'Content-Type':'application/json'},body:JSON.stringify({alias:'changed'})});
  assert.equal(noCsrf.status,401);
  const underage=client(),phone='+155'+suffix+'3';
  const sent=await underage.call('/auth/code','POST',{phone});assert.ok(sent.data.development_code);
  assert.equal((await underage.call('/auth/verify','POST',{phone,code:sent.data.development_code,birth:'2020-01-01',alias:'TEST ONLY underage',accepted:true,termsVersion:'2026-11-24'})).status,400);
  assert.equal((await adult.call('/photos','POST',upload(Buffer.from('<svg/>')),crypto.randomUUID())).status,400);
  assert.equal((await adult.call('/photos','POST',upload(png(1,1)),crypto.randomUUID())).status,400);
  const key=crypto.randomUUID(),raw=png();
  const first=await adult.call('/photos','POST',upload(raw),key);assert.equal(first.status,200,JSON.stringify(first.data));assert.ok(first.data.id);assert.equal(first.data.ai,null);
  const repeated=await adult.call('/photos','POST',upload(raw),key);assert.equal(repeated.status,200);assert.equal(repeated.data.id,first.data.id);
  const duplicate=await adult.call('/photos','POST',upload(raw),crypto.randomUUID());assert.equal(duplicate.data.id,first.data.id);
  const conflict=await adult.call('/photos','POST',upload(png(601,600)),key);assert.equal(conflict.status,409);
  assert.equal((await teen.call('/photos/'+first.data.id)).status,404);
  const image=await fetch(base+'/photos/'+first.data.id+'/image');assert.equal(image.status,401);
  assert.equal((await adult.call('/photos/'+first.data.id+'/publish','POST',{consent:true},crypto.randomUUID())).status,409);
  if(!config.data.inferenceReady){
   let photo;
   for(let i=0;i<20;i++){photo=await adult.call('/photos/'+first.data.id);if(photo.data.state==='error')break;await new Promise(r=>setTimeout(r,500))}
   assert.equal(photo.data.state,'error');assert.equal(photo.data.ai,null);assert.equal(photo.data.rating,null);
  }
  assert.equal((await adult.call('/photos/'+first.data.id,'DELETE')).status,204);
  assert.equal((await adult.call('/photos/'+first.data.id)).status,404);
  assert.equal((await adult.call('/me','DELETE')).status,204);a=null;
  assert.equal((await adult.call('/me')).status,401);
 }finally{
  if(a)await adult.call('/me','DELETE');
  if(t)await teen.call('/me','DELETE');
 }
});

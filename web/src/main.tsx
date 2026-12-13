import React,{useEffect,useRef,useState} from 'react';
import {createRoot} from 'react-dom/client';
import {api,ApiError,setCsrf,type Me,type Photo} from './api';
import {ru as t} from './ru';
import './style.css';
import {Moderator} from './Moderator';

type Page=0|1|2|3|4;
type Config={name:string;termsVersion:string;development:boolean;inferenceReady:boolean};
type Feed={item:null|{photo_id:string;user_id:string;alias:string;season_id:string;issue_token:string};remaining_today:number};
type Ranking={photoId:string;alias:string;rating:number;votes:number}[];
const number=(v:number|null)=>v===null?'—':new Intl.NumberFormat('ru',{minimumFractionDigits:1,maximumFractionDigits:1}).format(v);
const date=(v:string)=>new Intl.DateTimeFormat('ru',{day:'numeric',month:'long',year:'numeric'}).format(new Date(v));
const symbols=['◉','◇','▤','◷','⚙'];

function Modal({title,onClose,children}:{title:string;onClose:()=>void;children:React.ReactNode}){
 const ref=useRef<HTMLDialogElement>(null);
 useEffect(()=>{ref.current?.showModal()},[]);
 return <dialog ref={ref} onCancel={e=>{e.preventDefault();onClose()}} aria-labelledby="dialog-title"><div className="dialog-head"><h2 id="dialog-title">{title}</h2><button className="icon-button" onClick={onClose} aria-label={t.close}>×</button></div>{children}</dialog>
}
function Empty({title,text,icon='◇'}:{title:string;text:string;icon?:string}){return <div className="empty"><span className="empty-icon" aria-hidden>{icon}</span><h2>{title}</h2><p>{text}</p></div>}
function App(){
 const [config,setConfig]=useState<Config|null>(null),[me,setMe]=useState<Me|null>(null),[starting,setStarting]=useState(true);
 const [page,setPage]=useState<Page>(0),[photos,setPhotos]=useState<Photo[]>([]),[feed,setFeed]=useState<Feed|null>(null),[ranking,setRanking]=useState<Ranking>([]);
 const [season,setSeason]=useState(''),[busy,setBusy]=useState(false),[error,setError]=useState(''),[notice,setNotice]=useState(''),[online,setOnline]=useState(navigator.onLine);
 const [modal,setModal]=useState<null|'rules'|'publish'|'delete-photo'|'delete-account'|'report'|'block'>(null),[selected,setSelected]=useState<Photo|null>(null);
 const [consent,setConsent]=useState(false),[score,setScore]=useState<number|null>(null),[reason,setReason]=useState('foreign_photo'),[alias,setAlias]=useState('');
 async function initialize(){
  setStarting(true);setError('');
  const c=await api<Config>('/config').catch(()=>null);setConfig(c);
  try{const u=await api<Me>('/me');setMe(u);setCsrf(u.csrf);setAlias(u.alias)}catch(e){setMe(null);if(!(e instanceof ApiError)||e.status!==401)setError(t.apiUnavailable)}
  if(!c)setError(t.apiUnavailable);
  setStarting(false);
 }
 useEffect(()=>{if(config)document.title=config.name},[config]);
 useEffect(()=>{void initialize();const on=()=>setOnline(navigator.onLine);const expired=()=>{setMe(null);setCsrf('');setPhotos([]);setFeed(null);setRanking([]);setError(t.signInNeeded)};
 window.addEventListener('online',on);window.addEventListener('offline',on);window.addEventListener('session-expired',expired);
 return()=>{window.removeEventListener('online',on);window.removeEventListener('offline',on);window.removeEventListener('session-expired',expired)}},[]);
 async function task(action:()=>Promise<void>){if(busy)return;setBusy(true);setError('');setNotice('');try{await action()}catch(e){setError(e instanceof Error?e.message:t.apiUnavailable)}finally{setBusy(false)}}
 async function history(){setPhotos(await api<Photo[]>('/me/history'))}
 async function loadFeed(){const f=await api<Feed>('/feed');setFeed(f);setScore(null)}
 async function loadRanking(){const s=await api<{id:string}>('/seasons/current');setSeason(s.id);setRanking(await api<Ranking>('/seasons/'+s.id+'/ranking'))}
 useEffect(()=>{if(!me)return;void task(async()=>{if(page===0||page===3)await history();if(page===1&&me.publicAllowed)await loadFeed();if(page===2&&me.publicAllowed)await loadRanking()})},[me?.id,page]);
 const processing=photos.some(p=>['uploaded','queued','analyzing'].includes(p.state));
 useEffect(()=>{if(!me||!processing)return;const timer=setInterval(()=>{void history().catch(()=>{})},3000);return()=>clearInterval(timer)},[me?.id,processing]);
 function navigate(p:Page){setPage(p);setError('');setNotice('')}
 function open(kind:typeof modal,p?:Photo){setSelected(p??null);setConsent(false);setModal(kind)}
 async function upload(file:File,own:boolean){
  if(!file||!own)throw new Error(t.fileMissing);
  if(file.size>10*1024*1024)throw new Error(t.fileBig);
  if(!['image/jpeg','image/png','image/webp'].includes(file.type))throw new Error(t.fileType);
  const form=new FormData();form.append('file',file);form.append('own_photo','true');
  await api('/photos','POST',form,crypto.randomUUID());await history();
 }
 const latest=photos[0];
 const headerTitles=[t.resultTitle,t.feedTitle,t.rankingTitle,t.historyTitle,t.settingsTitle];
 const headerTexts=[t.resultIntro,t.feedIntro,t.rankingIntro,t.noHistoryText,t.privacyText];
 return <div className="app">
  <aside className="sidebar">
   <a className="brand" href="/" onClick={e=>{e.preventDefault();navigate(0)}}><span className="brand-mark" aria-hidden>◈</span><span>{config?.name??t.brandFallback}<small>{t.tagline}</small></span></a>
   <nav aria-label={t.account}>{t.nav.map((name,i)=><button key={name} className={page===i?'nav-item active':'nav-item'} onClick={()=>navigate(i as Page)}><span aria-hidden>{symbols[i]}</span>{name}{i===1&&me?.publicAllowed&&<span className="nav-badge">30</span>}</button>)}</nav>
   <div className="sidebar-note"><span aria-hidden>◌</span><strong>{t.privateTitle}</strong><p>{t.privateText}</p><button className="text-button" onClick={()=>open('rules')}>{t.termsTitle}</button></div>
   <div className="sidebar-account"><span className="avatar">{me?.alias.slice(0,1).toUpperCase()??'◌'}</span><span>{me?.alias??t.account}<small>{me?(me.publicAllowed?'18+':t.private):t.login}</small></span></div>
  </aside>
  <main>
   <div className="topbar"><span>{t.eyebrow}</span><button className="text-button" onClick={()=>open('rules')}>{t.termsTitle}</button></div>
   {!online&&<div className="alert" role="status">{t.offline}</div>}
   {config?.development&&<div className="dev-banner"><strong>{t.development}</strong><span>{t.notProduction}</span></div>}
   {error&&<div className="alert" role="alert">{error}<button className="text-button" onClick={()=>void initialize()}>{t.refresh}</button></div>}
   {notice&&<div className="success" role="status">{notice}</div>}
   {starting?<div className="empty" role="status">{t.loading}</div>:!me?<>
    <section className="hero"><div><p className="eyebrow">{t.tagline}</p><h1>{t.title}</h1><p className="hero-intro">{t.intro}</p><p className="subtle">{t.subjective}</p><button className="button" onClick={()=>document.getElementById("login-panel")?.scrollIntoView({behavior:"smooth",block:"start"})}>＋ Добавить фото</button><p className="subtle">Для загрузки фотографии сначала войдите по номеру телефона.</p></div><div className="hero-art" aria-hidden><div className="orbit"></div><div className="portrait"><div className="portrait-head"></div><div className="portrait-body"></div></div><span className="art-label">{t.private}</span><div className="art-caption"><span>◈</span>{t.localTitle}</div></div></section>
    <div className="onboarding-grid"><section className="panel" id="login-panel"><Auth config={config} busy={busy} run={task} rules={()=>open('rules')} onLogin={initialize}/></section><section className="benefits">{[[t.privateTitle,t.privateText,'◌'],[t.localTitle,t.localText,'◈'],[t.communityTitle,t.communityText,'◇']].map(([title,body,icon])=><article key={title}><span aria-hidden>{icon}</span><div><h3>{title}</h3><p>{body}</p></div></article>)}</section></div>
   </>:<>
    <header className="page-head"><div><p className="eyebrow">{t.tagline}</p><h1>{headerTitles[page]}</h1><p>{headerTexts[page]}</p></div>{page===3&&<button className="button secondary" onClick={()=>navigate(0)}>{t.newPhoto}</button>}</header>
    {!me.publicAllowed&&page!==4&&<div className="info">{t.privateOnly}</div>}
    {page===0&&<div className="result-grid">
     <section className="panel"><Upload busy={busy||!online} onUpload={(f,o)=>task(()=>upload(f,o))}/></section>
     <section className="panel result-panel">
      {latest?<PhotoCard photo={latest} large onPublish={()=>open('publish',latest)} onHide={()=>void task(async()=>{await api('/photos/'+latest.id+'/hide','POST');await history()})} onDelete={()=>open('delete-photo',latest)} publicAllowed={me.publicAllowed} busy={busy}/>:<Empty title={t.noPhotos} text={t.noPhotosText}/>}
     </section>
     {!config?.inferenceReady&&<div className="info full">{t.unavailableModel}</div>}
     <p className="disclaimer full">{t.subjective}</p>
    </div>}
    {page===1&&me.publicAllowed&&<section className="panel feed-panel"><div className="section-label"><span>{t.remaining} <strong>{feed?.remaining_today??'—'}</strong></span><span>0–10</span></div>
     {feed?.item?<><div className="feed-photo"><img src={'/api/v1/photos/'+feed.item.photo_id+'/image'} alt={t.feedAlt}/></div><h2>{feed.item.alias}</h2><fieldset className="score-picker"><legend>{t.chooseScore}</legend><div>{Array.from({length:11},(_,i)=><button type="button" key={i} aria-pressed={score===i} className={score===i?'chosen':''} onClick={()=>setScore(i)}>{i}</button>)}</div></fieldset>
      <div className="actions"><button className="button secondary" disabled={busy} onClick={()=>void task(loadFeed)}>{t.skip}</button><button className="button" disabled={busy||score===null||feed.remaining_today===0||!online} onClick={()=>void task(async()=>{const item=feed.item!;await api('/votes','POST',{photoId:item.photo_id,seasonId:item.season_id,issueToken:item.issue_token,value:score},crypto.randomUUID());await loadFeed();setNotice(t.voted)})}>{t.vote}</button></div>
      <div className="feed-tools"><button className="text-button" onClick={()=>open('report')}>{t.report}</button><button className="text-button danger-text" onClick={()=>open('block')}>{t.block}</button></div>
     </>:<Empty title={t.emptyFeed} text={t.emptyFeedText}/>}
     <button className="text-button" disabled={busy} onClick={()=>void task(loadFeed)}>{t.refresh}</button>
    </section>}
    {page===2&&me.publicAllowed&&<section className="panel"><div className="section-label"><span>{t.season} {season}</span><span>Europe/Moscow</span></div>{ranking.length?<div className="ranking">{ranking.map((r,i)=><article key={r.photoId}><span className="place">{i+1}</span><img src={'/api/v1/photos/'+r.photoId+'/image'} alt=""/><span>{r.alias}<small>{r.votes} {t.votes}</small></span><strong>{number(r.rating)}</strong></article>)}</div>:<Empty title={t.noRanking} text={t.noRankingText} icon="▤"/>}</section>}
    {page===3&&(photos.length?<div className="history-grid">{photos.map(p=><section className="panel" key={p.id+p.season}><PhotoCard photo={p} publicAllowed={me.publicAllowed} busy={busy} onPublish={()=>open('publish',p)} onHide={()=>void task(async()=>{await api('/photos/'+p.id+'/hide','POST');await history()})} onDelete={()=>open('delete-photo',p)}/></section>)}</div>:<section className="panel"><Empty title={t.noHistory} text={t.noHistoryText}/></section>)}
    {page===4&&<div className="settings-grid"><section className="panel"><h2>{t.account}</h2><form onSubmit={e=>{e.preventDefault();void task(async()=>{await api('/me','PATCH',{alias});setMe({...me,alias});setNotice(t.saved)})}}><label>{t.alias}<input required maxLength={60} value={alias} onChange={e=>setAlias(e.target.value)}/></label><label>{t.birth}<input type="date" readOnly value={me.birth}/></label><p className="subtle">{t.ageHint}</p><button className="button" disabled={busy||!online}>{t.save}</button></form><button className="text-button spaced" onClick={()=>void task(async()=>{await api('/auth/logout','POST');setMe(null);setCsrf('');setPhotos([]);setFeed(null);setRanking([]);navigator.serviceWorker?.controller?.postMessage('CLEAR')})}>{t.logout}</button></section>
     <section className="panel"><h2>{t.privacyTitle}</h2><p>{t.privacyText}</p><button className="button secondary" disabled={busy} onClick={()=>void task(async()=>{const response=await fetch('/api/v1/me/export',{credentials:'same-origin'});if(!response.ok){const error=await response.json();throw new Error(error.message)}const url=URL.createObjectURL(await response.blob());const link=document.createElement('a');link.href=url;link.download='my-data.zip';link.click();setTimeout(()=>URL.revokeObjectURL(url),1000)})}>{t.export}</button><p>{t.localText}</p><p>{t.subjective}</p><div className="danger-zone"><button className="button danger" onClick={()=>open('delete-account')}>{t.deleteAccount}</button></div></section></div>}
   </>}
   <footer><span>◈ {config?.name??t.brandFallback}</span><p>{t.subjective}</p></footer>
  </main>
  {modal==='rules'&&<Modal title={t.termsTitle} onClose={()=>setModal(null)}><p>{t.termsBody}</p><p className="subtle">{t.consentVersion} {config?.termsVersion??'2026-11-24'}</p><button className="button" onClick={()=>setModal(null)}>{t.close}</button></Modal>}
  {modal==='publish'&&selected&&<Modal title={t.publishTitle} onClose={()=>setModal(null)}><p>{t.publishText}</p><label className="check"><input type="checkbox" checked={consent} onChange={e=>setConsent(e.target.checked)}/>{t.publishConsent}</label><div className="actions"><button className="button secondary" onClick={()=>setModal(null)}>{t.cancel}</button><button className="button" disabled={!consent||busy||!online} onClick={()=>void task(async()=>{await api('/photos/'+selected.id+'/publish','POST',{consent:true},crypto.randomUUID());setModal(null);await history()})}>{t.confirmPublish}</button></div></Modal>}
  {modal==='delete-photo'&&selected&&<Modal title={t.removeTitle} onClose={()=>setModal(null)}><p>{t.removeText}</p><div className="actions"><button className="button secondary" onClick={()=>setModal(null)}>{t.cancel}</button><button className="button danger" disabled={busy||!online} onClick={()=>void task(async()=>{await api('/photos/'+selected.id,'DELETE');setModal(null);await history()})}>{t.deletePhoto}</button></div></Modal>}
  {modal==='delete-account'&&<Modal title={t.deleteAccountTitle} onClose={()=>setModal(null)}><p>{t.deleteAccountText}</p><label className="check"><input type="checkbox" checked={consent} onChange={e=>setConsent(e.target.checked)}/>{t.deleteConfirm}</label><div className="actions"><button className="button secondary" onClick={()=>setModal(null)}>{t.cancel}</button><button className="button danger" disabled={!consent||busy||!online} onClick={()=>void task(async()=>{await api('/me','DELETE');setMe(null);setCsrf('');setPhotos([]);setFeed(null);setRanking([]);setModal(null);setNotice(t.deletedAccount);navigator.serviceWorker?.controller?.postMessage('CLEAR')})}>{t.deleteAccount}</button></div></Modal>}
  {modal==='report'&&feed?.item&&<Modal title={t.reportTitle} onClose={()=>setModal(null)}><label>{t.reportReason}<select value={reason} onChange={e=>setReason(e.target.value)}>{Object.entries(t.reportReasons).map(([key,value])=><option key={key} value={key}>{value}</option>)}</select></label><button className="button spaced" disabled={busy||!online} onClick={()=>void task(async()=>{await api('/reports','POST',{photoId:feed.item!.photo_id,reason});setModal(null);await loadFeed();setNotice(t.reported)})}>{t.reportSend}</button></Modal>}
  {modal==='block'&&feed?.item&&<Modal title={t.block} onClose={()=>setModal(null)}><p>{feed.item.alias}</p><div className="actions"><button className="button secondary" onClick={()=>setModal(null)}>{t.cancel}</button><button className="button danger" disabled={busy||!online} onClick={()=>void task(async()=>{await api('/blocks','POST',{userId:feed.item!.user_id});setModal(null);await loadFeed();setNotice(t.blocked)})}>{t.block}</button></div></Modal>}
 </div>
}
function Auth({config,busy,run,rules,onLogin}:{config:Config|null;busy:boolean;run:(f:()=>Promise<void>)=>Promise<void>;rules:()=>void;onLogin:()=>Promise<void>}){
 const [phone,setPhone]=useState(''),[code,setCode]=useState(''),[birth,setBirth]=useState(''),[alias,setAlias]=useState(''),[accepted,setAccepted]=useState(false),[sent,setSent]=useState(false),[devCode,setDevCode]=useState(''),[countdown,setCountdown]=useState(0);
 useEffect(()=>{if(!countdown)return;const timer=setTimeout(()=>setCountdown(countdown-1),1000);return()=>clearTimeout(timer)},[countdown]);
 return <><p className="eyebrow">{t.login}</p><h2>{sent?t.code:t.privateTitle}</h2><form onSubmit={e=>{e.preventDefault();void run(async()=>{if(!sent){const result=await api<{development_code:string|null}>('/auth/code','POST',{phone});setSent(true);setDevCode(result.development_code??'');setCountdown(60)}else{await api('/auth/verify','POST',{phone,code,birth,alias,accepted,termsVersion:config?.termsVersion});await onLogin()}})}}>
 <label>{t.phone}<input type="tel" autoComplete="tel" required placeholder="+7 999 123-45-67" value={phone} readOnly={sent} onChange={e=>setPhone(e.target.value)}/><small>{t.phoneHint}</small></label>
 {sent&&<><label>{t.code}<input autoFocus required inputMode="numeric" autoComplete="one-time-code" pattern="[0-9]{6}" maxLength={6} value={code} onChange={e=>setCode(e.target.value)}/></label>{devCode&&<p className="info">{t.devCode} <strong>{devCode}</strong></p>}
 <div className="form-row"><label>{t.alias}<input required autoComplete="nickname" maxLength={60} value={alias} onChange={e=>setAlias(e.target.value)}/></label><label>{t.birth}<input type="date" required max={new Date().toISOString().slice(0,10)} value={birth} onChange={e=>setBirth(e.target.value)}/></label></div><p className="subtle">{t.ageHint}</p><label className="check"><input type="checkbox" required checked={accepted} onChange={e=>setAccepted(e.target.checked)}/>{t.terms}</label></>}
 <button className="button wide" disabled={busy||!config||!navigator.onLine}>{busy?t.busy:sent?t.verify:t.sendCode}</button>
 {sent&&<button type="button" className="text-button spaced" disabled={countdown>0||busy} onClick={()=>void run(async()=>{const result=await api<{development_code:string|null}>('/auth/code','POST',{phone});setDevCode(result.development_code??'');setCountdown(60)})}>{t.sendCode}{countdown>0?' ('+countdown+')':''}</button>}
 <button type="button" className="text-button spaced" onClick={rules}>{t.termsTitle}</button>
 </form></>
}
function Upload({busy,onUpload}:{busy:boolean;onUpload:(f:File,o:boolean)=>Promise<void>}){
 const [file,setFile]=useState<File|null>(null),[own,setOwn]=useState(false),[preview,setPreview]=useState(''),[error,setError]=useState('');
 useEffect(()=>{if(!file){setPreview('');return}const url=URL.createObjectURL(file);setPreview(url);return()=>URL.revokeObjectURL(url)},[file]);
 function choose(f:File|undefined){setError('');if(!f)return;if(!['image/jpeg','image/png','image/webp'].includes(f.type)){setError(t.fileType);return}if(f.size>10*1024*1024){setError(t.fileBig);return}setFile(f)}
 return <><div className="section-label"><span>{t.newPhoto}</span><span>{t.private}</span></div><h2>{t.uploadTitle}</h2><p>{t.photoGuide}</p><label className="dropzone" onDragOver={e=>e.preventDefault()} onDrop={e=>{e.preventDefault();choose(e.dataTransfer.files[0])}}>{preview?<img className="upload-preview" src={preview} alt={t.photoAlt}/>:<span className="upload-symbol" aria-hidden>＋</span>}<strong>{file?.name??t.pick}</strong><small>{t.uploadHint}</small><input type="file" accept="image/jpeg,image/png,image/webp" aria-label={t.pick} onChange={e=>choose(e.target.files?.[0])}/></label>
 {error&&<p className="field-error" role="alert">{error}</p>}<label className="check"><input type="checkbox" checked={own} onChange={e=>setOwn(e.target.checked)}/>{t.own}</label><button className="button wide" disabled={busy||!file||!own} onClick={()=>file&&void onUpload(file,own)}>{busy?t.busy:t.upload}</button></>
}
function PhotoCard({photo:p,large,publicAllowed,busy,onPublish,onHide,onDelete}:{photo:Photo;large?:boolean;publicAllowed:boolean;busy:boolean;onPublish:()=>void;onHide:()=>void;onDelete:()=>void}){
 return <><div className="section-label"><span>{date(p.created)}</span><span className={p.published?'pill':'pill muted'}>{p.published?t.published:t.private}</span></div><div className={large?'photo-result large':'photo-result'}><img src={'/api/v1/photos/'+p.id+'/image'} alt={t.photoAlt}/><div><p className="eyebrow">{t.states[p.state]??p.state}</p>{p.ai!==null?<><div className="rating-big">{number(p.rating)}<span>/ 10</span></div><span className="pill">{p.preliminary?t.provisional:t.enough}</span></>:<><h2>{t.states[p.state]??p.state}</h2><p>{t.reasons[p.reason]??t.waiting}</p></>}</div></div>
 {p.ai!==null&&<><div className="metrics"><div><span>{t.ai}</span><strong>{number(p.ai)}</strong></div><div><span>{t.community}</span><strong>{number(p.community)}</strong></div><div><span>{t.votes}</span><strong>{p.votes}</strong></div></div><p className="subtle">{t.formula}</p><p className="subtle">{t.season} {p.season} · {p.model_version}</p><div className="actions">{p.published?<button className="button secondary" disabled={busy} onClick={onHide}>{t.hide}</button>:<button className="button" disabled={busy||!publicAllowed||!['ready','hidden'].includes(p.state)} onClick={onPublish}>{t.publish}</button>}</div></>}
 <button className="text-button danger-text spaced" disabled={busy} onClick={onDelete}>{t.deletePhoto}</button></>
}
createRoot(document.getElementById('root')!).render(location.pathname==='/moderation'?<Moderator/>:<App/>);
if('serviceWorker' in navigator && import.meta.env.PROD)window.addEventListener('load',()=>{void navigator.serviceWorker.register('/sw.js').catch(()=>{})});

import {useEffect,useLayoutEffect,useRef,useState} from 'react';
import {api, ApiError, type Source} from './api.js';
import {clearBrowserBrowseCache} from './browse-session-cache.js';
import {clearBrowserCoverCache} from './cover-image.js';
import {t} from './i18n.js';

export function StorageControls(){
 const [busy,setBusy]=useState(false),[notice,setNotice]=useState(''),[stats,setStats]=useState<{databaseBytes:number;downloadBytes:number;backupBytes:number;backupCount:number}>();
 useEffect(()=>{void api.storage().then(setStats).catch(()=>undefined);},[]);
 const size=(value:number)=>{if(value>=1073741824)return (value/1073741824).toFixed(1)+' GiB';if(value>=1048576)return (value/1048576).toFixed(1)+' MiB';if(value>=1024)return (value/1024).toFixed(1)+' KiB';return value+' B';};
 const confirmation=useRef<HTMLDialogElement>(null);
 const cookieDialog=useRef<HTMLDialogElement>(null);
 const [sites,setSites]=useState<Source[]>();
 const [chosen,setChosen]=useState('');
 const siteName=(site:Source)=>typeof site.manifest?.name==='string'?site.manifest.name:site.source;
 const chooseSite=async()=>{
  setBusy(true);setNotice('');
  try {
   const installed:Source[]=[];
   let cursor:string|null=null;
   do {
    const page=await api.sources({limit:100,cursor:cursor??undefined});
    installed.push(...page.items.filter(site=>site.installed!==false));
    cursor=page.page.nextCursor;
   } while(cursor);
   setSites(installed);setChosen('');
  } catch {setNotice(t('操作未完成，请重试。'));}
  finally {setBusy(false);}
 };
 const clearCookies=async()=>{
  const site=sites?.find(entry=>entry.source===chosen);
  if(!site)return;
  setBusy(true);cookieDialog.current?.close();
  try {await api.clearSiteCookies(site.source);setNotice(t('已清除 {value0} 的 Cookie',{value0:siteName(site)}));}
  catch {setNotice(t('操作未完成，请重试。'));}
  finally {setBusy(false);}
 };
 const clear=async(action:()=>Promise<void>)=>{
  setBusy(true);setNotice('');
  try{await action();setNotice(t('缓存已清除'));}catch{setNotice(t('操作未完成，请重试。'));}finally{setBusy(false);}
 };
 const [preview,setPreview] = useState<Awaited<ReturnType<typeof api.previewReadDownloads>>>();
 // Show the dialog only after its target and impact have been rendered.
 useLayoutEffect(() => {
  if (sites && !cookieDialog.current?.open) cookieDialog.current?.showModal();
 }, [sites]);
 useLayoutEffect(() => {
  if (preview?.chapters && !confirmation.current?.open) confirmation.current?.showModal();
 }, [preview]);
 const reviewDeletion = async () => {
  setBusy(true);
  setNotice('');
  try {
   const selection = await api.previewReadDownloads();
   if (selection.chapters) setPreview(selection);
   else setNotice(t('已读章节没有可删除的下载文件'));
  } catch { setNotice(t('操作未完成，请重试。')); }
  finally { setBusy(false); }
 };
 const deleteRead = async () => {
  if (!preview?.chapters) return;
  setBusy(true);
  setNotice('');
  try {
   const result = await api.deleteReadDownloads(preview.revision);
   setNotice(t('已加入删除队列')+' · '+result.count);
   window.dispatchEvent(new Event('hp:invalidate'));
  } catch (error) {
   setNotice(error instanceof ApiError && error.status === 409
    ? t('下载列表已变化，请重新确认。') : t('操作未完成，请重试。'));
  } finally { setBusy(false); setPreview(undefined); }
 };
 return <section className="storage-controls">
 {stats && <>
  <h2>{t('服务器存储用量')}</h2>
  <dl className="storage-stats">
   <div><dt>{t('书库数据库')}</dt><dd>{size(stats.databaseBytes)}</dd></div>
   <div><dt>{t('全部下载')}</dt><dd>{size(stats.downloadBytes)}</dd></div>
   <div><dt>{t('备份文件（{value0} 份）',{value0:stats.backupCount})}</dt><dd>{size(stats.backupBytes)}</dd></div>
  </dl>
 </>}
 <h2>{t('浏览器缓存')}</h2>
 <p>{t('仅清除当前浏览器中的缓存，不删除收藏或下载。')}</p>
 <div className="action-row">
  <button className="chip" disabled={busy} onClick={()=>void clear(clearBrowserBrowseCache)}>{t('清除主页数据缓存')}</button>
  <button className="chip" disabled={busy} onClick={()=>void clear(clearBrowserCoverCache)}>{t('清除封面缓存')}</button>
 </div>
 <h2>{t('服务器上的下载文件')}</h2>
 <p>{t('只删除已读漫画章节的下载文件。再次离线阅读需重新下载。本地导入的作品不受影响。')}</p>
 <div className="action-row">
  <button className="chip" disabled={busy} onClick={()=>void reviewDeletion()}>{t('删除已读章节的下载文件')}</button>
 </div>
 <h2>{t('站点 Cookie')}</h2>
 <p>{t('清除后可能需要重新登录或再次通过站点验证。')}</p>
 <div className="action-row"><button className="chip" disabled={busy} onClick={()=>void chooseSite()}>{t('清除站点 Cookie')}</button></div>
 <dialog ref={cookieDialog} className="collection-dialog" aria-label={t('清除哪个站点的 Cookie？')}>
  <h3>{t('清除哪个站点的 Cookie？')}</h3>
  <p>{t('清除后可能需要重新登录或再次通过站点验证。')}</p>
  <label>{t('站点')}<select value={chosen} onChange={event=>setChosen(event.currentTarget.value)}>
   <option value="">—</option>
   {sites?.map(site=><option key={site.source} value={site.source}>{siteName(site)}</option>)}
  </select></label>
  <div className="action-row">
   <button className="chip" autoFocus onClick={()=>cookieDialog.current?.close()}>{t('取消')}</button>
   <button className="chip danger-action" disabled={!chosen} onClick={()=>void clearCookies()}>{t('清除此站 Cookie')}</button>
  </div>
 </dialog>
 <dialog className="collection-dialog" ref={confirmation} onCancel={() => setPreview(undefined)} aria-label={t('删除已读章节的下载文件')} aria-describedby="delete-read-impact">
  <h3>{t('删除已读章节的下载文件')}</h3>
  {preview && <p id="delete-read-impact">{t('将删除服务器上 {value0} 个章节的下载文件，预计释放 {value1}。', {value0: String(preview.chapters), value1: size(preview.bytes)})}</p>}
  <p>{t('只删除已读漫画章节的下载文件。再次离线阅读需重新下载。本地导入的作品不受影响。')}</p>
  <div className="action-row">
   <button className="chip" autoFocus onClick={()=>{confirmation.current?.close();setPreview(undefined);}}>{t('取消')}</button>
   <button className="chip danger-action" disabled={busy || !preview?.chapters} onClick={()=>{confirmation.current?.close();void deleteRead();}}>{t('删除 {value0} 个章节的下载文件', {value0: preview?.chapters ?? 0})}</button>
  </div>
 </dialog>
 {notice && <p role="status">{notice}</p>}
 </section>;
}

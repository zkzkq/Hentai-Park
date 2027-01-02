import {useEffect,useRef,useState} from 'react';
import {request,mediaUrl,type MediaTokenRequest} from './api.js';
import {useMediaGrant} from './media-grant.js';
import {t} from './i18n.js';
import {usePreferences} from './preferences.js';

export function PreviewGrid({ title, className, loading, children }: {
  title: string; className: string; loading?: boolean; children: React.ReactNode;
}) {
  const prefs = usePreferences();
  const columns = Number(prefs.settings.previewColumns);
  // Honor the requested column count only where every preview remains usable.
  const gridTemplateColumns = columns
    ? `repeat(auto-fill, minmax(min(100%, max(72px, calc((100% - ${columns - 1} * var(--preview-gap)) / ${columns}))), 1fr))`
    : undefined;
  return <>
    <div className="preview-grid-header">
      <h2>{title}</h2>
      {!loading && <select
        aria-label={t('详情页每行预览图数')}
        value={columns}
        disabled={!prefs.ready}
        onChange={event => void prefs.save({ previewColumns: Number(event.target.value) })}
      >
        <option value={0}>{t('自动')}</option>
        {[2,3,4,5,6,7,8].map(n => <option key={n} value={n}>{t('每行 {count} 个', {count: n})}</option>)}
      </select>}
    </div>
    <div className={className} style={{gridTemplateColumns}}>
      {children}
    </div>
  </>;
}

export type Thumbnail={index?:number;width?:number;height?:number;offsetX?:number;offsetY?:number;mediaAuthorization:MediaTokenRequest};
function ThumbnailImage({item,page,href,navigate}:{item:Thumbnail;page:number;href?:string;navigate?:(href:string)=>void}) {
 const [attempt,setAttempt]=useState(0),[failed,setFailed]=useState(false);const grant=useMediaGrant(item.mediaAuthorization,attempt);
 const alt=t('页面预览')+' '+page;
 const url=grant.token?mediaUrl(grant.token):undefined;
 const unavailable=Boolean(grant.error)||failed;
 const content=unavailable?<span>{alt}</span>:!url?<span role="status">{t('正在读取图片')}</span>
   :item.width&&item.height?<svg role="img" aria-label={alt} viewBox={`${item.offsetX??0} ${item.offsetY??0} ${item.width} ${item.height}`}><image href={url} onError={()=>setFailed(true)}/></svg>
   :<img src={url} alt={alt} loading="lazy" onError={()=>setFailed(true)}/>;
 return <div className="work-thumbnail-link">{href?<a href={href} aria-label={t('阅读第')+page+t('页')} onClick={event=>{if(navigate&&event.button===0&&!event.ctrlKey&&!event.metaKey&&!event.shiftKey&&!event.altKey){event.preventDefault();navigate(href);}}}>{content}</a>:content}
   {unavailable?<button className="chip" onClick={()=>{setFailed(false);setAttempt(n=>n+1);}}>{t('重试图片')}</button>:null}</div>;
}
const initialCount = 8;
const batchSize = 20;
const emptyThumbnails: Thumbnail[] = [];

export function ThumbnailPanel({source,workId,available,total,readHref,navigate,initialItems=emptyThumbnails}:{initialItems?:Thumbnail[];source:string;workId:string;available:boolean;total?:number;readHref?:string;navigate?:(href:string)=>void}) {
  const [items,setItems] = useState(initialItems);
  const [visible,setVisible] = useState(initialCount);
  const [hasNext,setHasNext] = useState(available);
  const [page,setPage] = useState(1);
  const [busy,setBusy] = useState(false);
  const [error,setError] = useState('');
  const active = useRef<AbortController|undefined>(undefined);
  const section = useRef<HTMLElement>(null);
  const moreButton = useRef<HTMLButtonElement>(null);
  const base = '/api/v1/works/'+[source,workId].map(encodeURIComponent).join('/');
  useEffect(()=>{
    setItems(initialItems);
    setPage(1);
    setVisible(initialCount);
    setError('');
    setBusy(false);
    setHasNext(available && (total===undefined || initialItems.length<total));
    return ()=>active.current?.abort();
  },[base,available,total,initialItems]);

  async function more() {
    if (busy) return;
    if (visible<items.length) {
      setVisible(Math.min(items.length,visible+batchSize));
      return;
    }
    const abort = new AbortController();
    active.current = abort;
    setBusy(true);
    setError('');
    try {
      const value = await request<{items:Thumbnail[];hasNext:boolean}>(base+'/thumbnails?page='+page,{signal:abort.signal});
      if (abort.signal.aborted) return;
      const identity = (row:Thumbnail)=>JSON.stringify([row.index,row.mediaAuthorization.resourceKey,row.offsetX,row.offsetY]);
      const seen = new Set(items.map(identity));
      const fresh = value.items.filter(row=>!seen.has(identity(row)) && Boolean(seen.add(identity(row))));
      if (!fresh.length && value.hasNext) throw new Error(t('来源未返回新的页面预览，请重试。'));
      setItems([...items,...fresh]);
      setVisible(items.length+Math.min(fresh.length,batchSize));
      setPage(page+1);
      setHasNext(value.hasNext);
    } catch(reason) {
      if (!abort.signal.aborted) setError(String(reason));
    } finally {
      if (!abort.signal.aborted) setBusy(false);
    }
  }

  function collapse() {
    setVisible(initialCount);
    setError('');
    requestAnimationFrame(()=>{
      moreButton.current?.focus({preventScroll:true});
      section.current?.scrollIntoView({block:'start'});
    });
  }

  if (!items.length && !hasNext && !error) return null;
  return <section className="work-thumbnail-section" ref={section}>
    <PreviewGrid title={t('页面预览')} className="work-thumbnail-grid">
      {items.slice(0,visible).map((item,index)=>{
        const number=(item.index??index)+1;
        return <figure key={item.index??index}>
          <ThumbnailImage item={item} page={number} href={readHref?readHref+'?page='+number:undefined} navigate={navigate}/>
          <figcaption>{number}</figcaption>
        </figure>;
      })}
    </PreviewGrid>
    {busy && <p role="status">{t("正在读取页面预览")}</p>}
    {error && <p role="alert">{error}</p>}
    <div className="action-row">
      {(visible<items.length || hasNext) && <button ref={moreButton} className="chip" disabled={busy} onClick={()=>void more()}>{t(error?'重试':'加载更多预览')}</button>}
      {Math.min(visible,items.length)>initialCount && <button className="chip" disabled={busy} onClick={collapse}>{t('收起')}</button>}
    </div>
  </section>;
}

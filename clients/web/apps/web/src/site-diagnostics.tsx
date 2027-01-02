import { useEffect, useRef, useState } from 'react';
import { request } from './api.js';
import { t } from './i18n.js';

export type Endpoint = {key:string;origin:string};
type Step = {name:string;code:string;ms?:number};
type Route = Endpoint & {steps:Step[]};
type Report = {source:string;routes:Route[]};
const labels:Record<string,string> = {
  feed:'首页',ranking:'排行榜',search:'搜索',page2:'第二页',detail:'详情',cover:'封面',comments:'评论',
  comic:'漫画',novel:'小说',article:'图文',media:'媒体',filters:'筛选',offers:'游戏资源',game:'游戏',
  card:'角色卡',magnets:'磁链',subscription:'订阅',reverse:'图片反搜',
};

const status:Record<string,string> = {
  speed:'响应测速', entry:'当前首选域名', OK:'检查通过',
  SKIPPED:'未执行', RESOLVED:'仅解析地址', UPLOAD_REQUIRED:'需要手动上传',
  account:'站点账号',
  NO_CREDENTIALS:'未配置登录凭证，已跳过检查',
  INVALID_CREDENTIALS:'登录凭证无效或已过期，请重新登录',
  AUTH_UNVERIFIED:'无法确认登录状态，请先登录后重试',
  LOGIN_REQUIRED:'需要登录',
  NO_SAMPLE:'无可用样本', ERROR:'连通性检查失败', CONFIG:'站点配置无效',
};
const localized=(key:string)=>labels[key] || status[key] ? t(labels[key]??status[key]) : key;
function summary(routes:Route[]) {
  const steps = routes.flatMap(r=>r.steps);
  const auth = steps.find(s=>s.name==='account' || s.code==='INVALID_CREDENTIALS');
  if (auth) return localized(auth.code);
  if (!routes.length) return t('连通性检查失败');
  if (routes.every(passed)) return t('检查通过');
  return steps.some(s=>s.code==='OK') ? t('部分可用') : t('连通性检查失败');
}

export function EndpointOrder({endpoints,value,change}:{endpoints:Endpoint[];value:string;change:(next:string)=>void}) {
  const map=new Map(endpoints.map(e=>[e.key,e.origin]));
  const order=[...new Set([...value.split(','),...map.keys()])].filter(key=>map.has(key));
  const move=(i:number,j:number)=>{
    const next=[...order];
    next.splice(j,0,...next.splice(i,1));
    change(next.join(','));
  };
  return <section className="endpoint-list" aria-label={t('访问域名')}>
    <div className="endpoint-heading">
      <strong>{t('访问域名')}</strong>
      <button type="button" onClick={()=>change('')}>{t('恢复默认')}</button>
    </div>
    <ol>
      {order.map((key,i)=>{
        const host=map.get(key)?.replace(/^https:\/\//,'');
        return <li key={key}>
          <span>{i+1}</span><bdi>{host}</bdi>
          {[-1,1].map(offset=>{
            const label=t(offset<0?'上移':'下移');
            return <button key={offset} type="button" title={label} aria-label={label+' '+host}
              disabled={i+offset<0 || i+offset>=order.length} onClick={()=>move(i,i+offset)}>
              <svg width="20" height="20" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="2" strokeLinecap="round" strokeLinejoin="round" aria-hidden="true">
                <path d={offset<0?'M5 15l7-7 7 7':'M5 9l7 7 7-7'}/>
              </svg>
            </button>;
          })}
        </li>;
      })}
    </ol>
  </section>;
}

const passed=(r:Route)=>r.steps.some(s=>s.code==='OK') && r.steps.every(s=>['OK','SKIPPED','RESOLVED'].includes(s.code));
export function SiteDiagnostics({sources,names,apply}:{
  sources:string[];names:Record<string,string>;apply?:(order:string)=>void;
}) {
  const [total,setTotal]=useState(0);
  const [cancelled,setCancelled]=useState(false);
  const [results,setResults]=useState<Report[]>([]);
  const [busy,setBusy]=useState(false);
  const active=useRef<AbortController | null>(null);
  const panel=useRef<HTMLElement>(null);
  const scope=sources.join(',');
  useEffect(()=>{
    setResults([]);setBusy(false);setCancelled(false);setTotal(0);
    const settings=panel.current?.closest('details');
    const toggle=()=>{
      if (settings && !settings.open && active.current) {
        active.current.abort();
        setCancelled(true);
      }
    };
    settings?.addEventListener('toggle',toggle);
    return ()=>{
      settings?.removeEventListener('toggle',toggle);
      active.current?.abort();
      active.current=null;
    };
  },[scope]);
  const start=async(ids:string[])=>{
    if(active.current)return;
    const controller=new AbortController();
    active.current=controller;
    setBusy(true);setResults([]);setTotal(ids.length);setCancelled(false);
    const queue=ids.values();
    async function run(){
      for(const source of queue){
        if(controller.signal.aborted)break;
        try{
          const response=await request<{routes:Route[]}>('/api/v1/sources/'+encodeURIComponent(source)+'/diagnostics',{
            method:'POST',signal:controller.signal,
            body:JSON.stringify({all:true,speed:true,pages:true,full:true}),
          });
          if(!controller.signal.aborted)setResults(old=>[...old,{source,routes:response.routes}]);
        } catch {
          if(!controller.signal.aborted)setResults(old=>[...old,{source,routes:[]}]);
        }
      }
    }
    try{await Promise.all([run(),run()]);}
    finally{if(active.current===controller){active.current=null;setBusy(false);}}
  };
  const failed=results.filter(r=>!r.routes.length||r.routes.some(route=>!passed(route) && route.steps[0]?.code!=='NO_CREDENTIALS'));
  if(!sources.length)return null;
  const note = t('检查所有域名的响应时间和页面连通性');
  return <section ref={panel} className="settings-panel site-diagnostics" aria-label={t('站点诊断')}>
    <div className="diagnostic-header">
      <div>
        <h2>{t('站点诊断')} · {sources.length}</h2>
        <small>{note}</small>
      </div>
      {busy ? <button type="button" className="chip" onClick={()=>{
        active.current?.abort();setCancelled(true);
      }}>{t('取消')}</button> : <>
        {!!failed.length && <button type="button" className={failed.length===sources.length?"primary-link":"chip"} onClick={()=>void start(failed.map(f=>f.source))}>
          {t('复查失败站点')} · {failed.length}
        </button>}
        {failed.length!==sources.length && <button type="button" className="primary-link" onClick={()=>void start(sources)}>{total?t('重新检查'):t('开始检查')}</button>}
      </>}
    </div>
    <small>{t('使用服务器网络检查。')}{t('仅解析地址不代表已播放。检查不会自动上传图片。')}</small>
    {total>0 && <div role="status" className="diagnostic-status">
      {busy && <progress aria-label={t('站点诊断')} max={total} value={results.length||undefined}/>}
      {cancelled ? t('已取消') : busy ? t('正在检查') : t('已完成')} · {results.length}/{total}
    </div>}
    {results.map(({source,routes})=>{
      const heading=<><strong>{names[source]||source}</strong><span>{summary(routes)}</span></>;
      if(!routes.some(r=>r.steps.some(s=>s.name!=='account')))
        return <div className="diagnostic-line" key={source}>{heading}</div>;
      return <details key={source} open={sources.length===1}>
        <summary>{heading}</summary>
        {routes.map(r=><div className="route-checks" key={r.key}>
          <strong>{r.origin?.replace(/^https:\/\//,'')||r.key}</strong>
          {r.steps.map(s=><div key={s.name}>
            <span>{localized(s.name)}</span><span>{localized(s.code)}</span>
            {s.ms!=null && <small>{s.ms} ms</small>}
          </div>)}
        </div>)}
        {apply && routes.length>1 && routes.some(passed) && <button type="button" className="chip" onClick={()=>
          apply([...routes].sort((a,b)=>Number(passed(b))-Number(passed(a)) || (a.steps[0]?.ms??Infinity)-(b.steps[0]?.ms??Infinity))
            .map(r=>r.key).join(','))}>{t('按结果排序')}</button>}
      </details>;
    })}
  </section>;
}

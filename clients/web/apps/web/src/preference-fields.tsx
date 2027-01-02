import { NumberField } from './shared/number-field.js';
import {preferenceDefinitions,type PreferenceKey} from '@hentai-park/domain-model';
import {t} from './i18n.js';
const labels: Partial<Record<PreferenceKey, string>> = {
  seedColor: '主题色',
  gridColumns: '每行封面数',
  homePreferLatest: '优先显示站点的最新作品',
  previewColumns: '详情页每行预览图数',
  albumColumns: '相册列数',
  albumCollapsed: '默认收起同一作品的图片和视频',
  askCategoryOnFavorite: '收藏时选择分类',
  librarySort: '收藏排序',
  librarySortAsc: '按升序排列收藏',
  libraryDisplay: '收藏视图',
  historyDisplay: '历史视图',
  showContinueShelf: '在发现页显示「继续看」',
  showHistoryTab: '在收藏中显示「历史」页签',
  downloadDisplay: '下载视图',
  libraryFilterKind: '作品类型',
  libraryFilterDownloaded: '只显示已下载的作品',
  libraryFilterUnread: '只显示有未读章节的作品',
  badgeUnread: '显示未读章节数',
  badgeDownloaded: '显示已下载标记',
  badgeSource: '显示来源站点',
  libraryUpdateHours: '检查收藏更新的频率',
  updateOnlyMultiChapter: '仅检查多章节作品的更新',
  updateSkipUnread: '跳过有未读章节的作品',
  updateSkipNotStarted: '检查更新时跳过尚未阅读的作品',
  autoDownloadNew: '自动下载收藏作品的新章节',
  deleteAfterRead: '自动删除已读章节的下载文件',
  autoSourceUpdates: '自动检查站点插件更新',
  autoBackupHours: '自动备份频率',
  autoBackupKeep: '自动备份保留份数',
  tagDownloadReminders: '提醒下载标签词包',
  autoTranslateSearch: '自动翻译搜索关键词',
  autoTranslateContent: '自动翻译可见内容',
  appLockAfter: '离开多久后重新锁定',
  danmakuArea: '弹幕区域',
  readerSplitWide: '将宽图拆成左右两页',
  readerTapLayout: '点击翻页区域',
  readerTapInvertH: '左右对调翻页区域',
  readerTapInvertV: '上下对调翻页区域',
  readerOrientation: '漫画屏幕方向',
  novelMode: '小说阅读模式',
  novelAnimate: '小说翻页动画',
  novelAutoScroll: '自动滚动速度',
  novelShowStatus: '显示阅读状态栏',
  novelTapToPage: '小说点击翻页',
  novelOrientation: '小说屏幕方向',
  verticalPlaybackMode: '竖屏播放模式',
  shortVideoPreloadCount: '提前加载的视频数',
  shortVideoRetainedCount: '保留供回看的视频数',
  dataSavingMode: '省流量模式',
  cacheLimitMb: '服务器图片与相册缓存上限',
  pdfPagesPerFile: '每个 PDF 的页数上限（0 为不分卷）',
  preloadPages: '提前加载的漫画页数',
  readerMode: '漫画默认翻页方式',
  readerDual: '双页模式',
  readerCoverSingle: '双页模式下单独显示第一页',
  readerCrop: '裁剪白边',
  readerDim: '画面调暗程度',
  readerWarm: '暖色滤镜强度',
  readerGrayscale: '灰度阅读',
  readerInvert: '反色阅读',
  readerBackground: '阅读背景',
  readerShowPageNumber: '显示页码',
  readerAnimate: '翻页动画',
  readerGap: '页面间距',
  tapToPage: '点击翻页',
  keepScreenOn: '阅读时保持屏幕常亮',
  novelFontSize: '小说字号',
  novelLineHeight: '小说行高',
  novelLetterSpacing: '小说字间距',
  novelMargin: '小说页边距',
  novelParagraphGap: '小说段间距',
  novelFont: '小说字体',
  novelBold: '小说粗体',
  novelJustify: '小说两端对齐',
  novelIndent: '小说首行缩进',
  novelTheme: '小说主题',
  novelDim: '画面调暗程度',
  novelKeepScreenOn: '小说阅读时保持屏幕常亮',
  voiceBackgroundPlayback: '在后台继续播放音声',
  playbackRate: '播放速度',
  imageConcurrency: '同时加载的图片数上限',
};
export function preferenceLabel(key: string) { return labels[key as PreferenceKey]; }
const lockDelays: Record<number, string> = { 0: '立即', 60: '1 分钟', 300: '5 分钟', 900: '15 分钟' };
const choices: Record<string, string> = {
  grid: '网格',
  list: '列表',
  added: '收藏时间',
  read: '阅读时间',
  title: '标题',
  updated: '最近更新',
  all: '全部',
  comic: '漫画',
  video: '视频',
  voice: '音声',
  novel: '小说',
  tavern: '酒馆',
  game: '游戏',
  article: '文章',
  mixed: '混合',
  unknown: '未知',
  topQuarter: '顶部四分之一',
  topHalf: '顶部一半',
  bottomHalf: '底部一半',
  full: '全屏',
  auto: '自动',
  portrait: '竖屏',
  scroll: '滚动',
  paged: '分页',
  standard: '首页只显示站点入口',
  super: '首页和站点页均不自动加载作品',
  vertical: '上下滚动',
  leftToRight: '从左到右',
  rightToLeft: '从右到左',
  off: '关',
  landscape: '横屏双页',
  always: '始终双页',
  black: '黑色',
  gray: '灰色',
  white: '白色',
  system: '跟随系统',
  serif: '衬线字体',
  monospace: '等宽字体',
  paper: '暖纸',
  green: '护眼绿',
  dark: '深色',
};
const descriptions: Partial<Record<PreferenceKey, string>> = {
  badgeDownloaded: '只下载了部分章节的作品也会显示此标记。',
  autoDownloadNew: '书库更新发现新章节后自动加入下载队列',
  deleteAfterRead: '章节标为已读后，下载文件会自动删除。再次离线阅读需重新下载。本地导入的作品不受影响。',
  shortVideoRetainedCount: '仅在当前页面保留视频缓冲，方便回看。设为 0 可关闭。',
  shortVideoPreloadCount: '开启省流量模式时，不提前加载后续视频。',
  cacheLimitMb: '图片和相册分别使用此上限。设为 0 可停止缓存，不影响下载文件。',
  autoBackupHours: '服务器运行时会定期检查是否需要备份，关闭浏览器不影响备份。',
};
export function preferenceDescription(key: string) { return descriptions[key as PreferenceKey]; }

type FieldGroup = { title: string; keys: PreferenceKey[] };
export const comicGroups: FieldGroup[] = [
  { title: '阅读布局', keys: ['readerMode', 'readerDual', 'readerCoverSingle', 'readerSplitWide', 'readerCrop', 'readerGap', 'readerOrientation'] },
  { title: '翻页操作', keys: ['tapToPage', 'readerTapLayout', 'readerTapInvertH', 'readerTapInvertV', 'readerAnimate'] },
  { title: '阅读显示', keys: ['readerBackground', 'readerShowPageNumber', 'keepScreenOn', 'preloadPages'] },
  { title: '滤镜', keys: ['readerDim', 'readerWarm', 'readerGrayscale', 'readerInvert'] },
];
export const novelGroups: FieldGroup[] = [
  { title: '阅读与翻页', keys: ['novelMode', 'novelTapToPage', 'novelAnimate', 'novelAutoScroll', 'novelOrientation'] },
  { title: '文字排版', keys: ['novelFont', 'novelFontSize', 'novelBold', 'novelLineHeight', 'novelLetterSpacing', 'novelParagraphGap', 'novelMargin', 'novelJustify', 'novelIndent'] },
  { title: '阅读显示', keys: ['novelTheme', 'novelDim', 'novelShowStatus', 'novelKeepScreenOn'] },
];
export const shelfGroups: FieldGroup[] = [
  { title: '视图布局', keys: ['libraryDisplay', 'historyDisplay', 'downloadDisplay'] },
  { title: '作品卡片显示信息', keys: ['badgeUnread', 'badgeDownloaded', 'badgeSource'] },
  { title: '收藏排序与筛选', keys: ['askCategoryOnFavorite', 'librarySort', 'librarySortAsc', 'libraryFilterKind', 'libraryFilterDownloaded', 'libraryFilterUnread'] },
  { title: '书库更新', keys: ['libraryUpdateHours', 'updateOnlyMultiChapter', 'updateSkipUnread', 'updateSkipNotStarted', 'autoDownloadNew'] },
  { title: '下载与清理', keys: ['pdfPagesPerFile', 'deleteAfterRead'] },
];

export function PreferenceGroups({ groups, settings, onChange }: {
  groups: FieldGroup[];
  settings: Record<string, unknown>;
  onChange: (patch: Record<string, unknown>) => void;
}) {
  return <>{groups.map(({ title, keys }) => (
    <fieldset key={title} className="settings-group preference-group-fields">
      <legend>{t(title)}</legend>
      <PreferenceFields keys={keys} settings={settings} onChange={onChange} />
    </fieldset>
  ))}</>;
}

function choiceLabel(key: PreferenceKey, option: string | number) {
  if (key === 'appLockAfter') return t(lockDelays[Number(option)]!);
  if (key === 'libraryUpdateHours' || key === 'autoBackupHours') {
    return option === 0 ? t('关') : t('每 {hours} 小时', { hours: option });
  }
  if ((key === 'previewColumns' || key === 'gridColumns') && option === 0) return t('自动');
  if (key.endsWith('Orientation') && option === 'landscape') return t('横屏');
  if (key === 'verticalPlaybackMode') {
    return t(option === 'standard' ? '标准模式' : option === 'immersive' ? '沉浸模式' : '首次播放时询问');
  }
  return t(choices[String(option)] ?? String(option));
}

export function PreferenceFields({ keys, settings, onChange, disabled = false }: {
  keys: PreferenceKey[];
  settings: Record<string, unknown>;
  onChange: (patch: Record<string, unknown>) => void;
  disabled?: boolean;
}) {
  return <>{keys.map(key => {
    const rule = preferenceDefinitions[key];
    const value = settings[key] ?? rule.default;
    const label = t(labels[key] ?? key);
    const change = (next: boolean | string | number) => onChange({ [key]: next });
    let control;
    if (key === 'seedColor') {
      control = <input type="color" value={'#' + (Number(value) >>> 0).toString(16).padStart(8, '0').slice(-6)}
        onChange={event => change(parseInt('ff' + event.target.value.slice(1), 16))} />;
    } else if (key === 'readerTapLayout') {
      control = (
        <select aria-label={label} value={Number(value)} disabled={disabled} onChange={event => change(Number(event.target.value))}>
          {['自动（随阅读模式）', '左右分区', 'L 形', 'Kindle 式', '边缘', '已关闭'].map((text, index) =>
            <option key={index} value={index}>{t(text)}</option>)}
        </select>
      );
    } else if (typeof rule.default === 'boolean') {
      control = <input type="checkbox" role="switch" checked={value === true} disabled={disabled}
        onChange={event => change(event.target.checked)} />;
    } else if ('choices' in rule) {
      control = (
        <select aria-label={label} value={String(value)} disabled={disabled}
          onChange={event => change(typeof rule.default === 'number' ? Number(event.target.value) : event.target.value)}>
          {rule.choices.map(option => <option key={option} value={option}>{choiceLabel(key, option)}</option>)}
        </select>
      );
    } else if ('min' in rule) {
      control = (
        <NumberField label={label} min={rule.min} max={rule.max}
          step={key === 'playbackRate' ? .05 : ['cacheLimitMb', 'pdfPagesPerFile', 'preloadPages', 'shortVideoPreloadCount',
            'shortVideoRetainedCount', 'imageConcurrency', 'novelFontSize', 'novelMargin', 'novelParagraphGap',
            'readerGap', 'novelAutoScroll'].includes(key) ? 1 : .1}
          unit={key === 'cacheLimitMb' ? 'MiB' : key === 'playbackRate' ? '×' : key === 'novelAutoScroll' ? 'px/s' :
            ['novelFontSize', 'novelMargin', 'novelParagraphGap', 'readerGap', 'novelLetterSpacing'].includes(key) ? 'px' : undefined}
          suggestions={key === 'playbackRate' ? [.5, .75, 1, 1.25, 1.5, 1.75, 2] : undefined}
          value={Number(value)} disabled={disabled} onCommit={change} />
      );
    }
    const description = descriptions[key];
    return (
      <label key={key} className="preference-field">
        <span>{label}{description && <small>{t(description)}</small>}</span>
        {control}
      </label>
    );
  })}</>;
}

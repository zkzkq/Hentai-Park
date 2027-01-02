import type {NetworkConfirmation} from '@hentai-park/source-contract';
import {toPluginError} from '@hentai-park/source-contract';
import type {Page} from 'playwright';
import type {BrowserRoute} from './index.js';
import {readFileSync} from 'node:fs';

// Fixed, packaged host scripts. No plugin source or page text is executed as code.
const inspect = readFileSync(new URL('../../../../../native/park-ffi/src/confirmation.js', import.meta.url), 'utf8');
const ready = readFileSync(new URL('../../../../../native/park-ffi/src/verification-ready.js', import.meta.url), 'utf8');

/** A navigation can destroy an evaluation context; that is a transport failure, never invalid plugin data. */
export function browserOperationError(error:unknown){
  if(error instanceof Error&&/Execution context was destroyed|Cannot find context|Target (?:page|closed)|(?:page|context|browser) has been closed|Failed to fetch|NetworkError when attempting to fetch/i.test(error.message))return toPluginError({code:'NETWORK',details:{reason:'RESPONSE_STREAM',transport:'browser'}});
  return toPluginError(error);
}

// A declared form may be submitted natively or by the top document's own submit handler.
export function matchesBirthSubmission(request: ReturnType<BrowserRoute['request']>, action?: string) {
  return request.method() === 'POST' && request.url() === action && !request.redirectedFrom?.() &&
    !request.frame().parentFrame() && (request.isNavigationRequest() || ['xhr', 'fetch'].includes(request.resourceType()));
}

type Snapshot = {
  valid: boolean; ready: boolean; gate: boolean; receipt: boolean; loading: boolean;
  documentId: number; formAction?: string; action: HTMLElement | null;
};

export async function confirmPage(
  page: Pick<Page, 'evaluateHandle' | 'waitForLoadState'>,
  declaration: NetworkConfirmation, expectedUrl?: string, act = false, timeout = 20000, submittedDocument?: number,
  allowForm?: (action: string) => void,
) {
  const args = JSON.stringify(JSON.stringify({declaration, expectedUrl, act, submittedDocument}));
  const expression = `(() => {
    const {declaration: conf, expectedUrl, act: allowed, submittedDocument} = JSON.parse(${args});
    const act = allowed && submittedDocument !== performance.timeOrigin;
    const target = expectedUrl || location.href;
    const inspect = ${inspect};
    const action = act && conf.auto?.birthDate ? inspect(conf, target, false, 'action') : null;
    const result = action && !action.startsWith('ACTION:') ? action : inspect(conf, target, !act, 'prepare');
    const state = typeof result === 'string' ? result : 'SUBMITTED';
    const ready = state.startsWith('READY:') && (${ready})({gate:conf.selector,ready:conf.readySelector});
    return {
      valid: state !== 'ERROR', ready, documentId: performance.timeOrigin,
      gate: ['WAITING','NOT_MATCHED','SUBMITTED'].includes(state),
      receipt: state === 'RECEIPT', loading: state === 'LOADING',
      action: state === 'SUBMITTED' ? result : null,
      formAction: action?.startsWith('ACTION:') ? action.slice(7) : undefined
    };
  })()`;
  const prepared = await page.evaluateHandle<Snapshot>(expression).catch(error => { throw browserOperationError(error); });
  try {
    const state = await prepared.evaluate(({action, ...state}) => state);
    const property = await prepared.getProperty('action');
    try {
      const button = property.asElement();
      if (!button || !state.valid || !act) return {...state, acted: false, navigated: false};
      if (state.formAction) allowForm?.(state.formAction);
      await button.click({timeout});
      await page.waitForLoadState('domcontentloaded', {timeout});
      const current = await page.evaluateHandle(() => performance.timeOrigin);
      try {
        return {...state, acted: true, navigated: await current.jsonValue() !== state.documentId};
      } finally { await current.dispose(); }
    } finally { await property.dispose(); }
  } catch (error) { throw browserOperationError(error); }
  finally { await prepared.dispose(); }
}

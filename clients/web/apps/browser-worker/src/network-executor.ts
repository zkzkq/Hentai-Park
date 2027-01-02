// 执行受限的浏览器网络请求。对照文档状态及调用时限，将未解决的验证交还给发起页面。
import dns from 'node:dns/promises';
import { createHash } from 'node:crypto';
import {
  BrowserDocumentQueue,
  validateNetworkUrl,
  hostAllowed,
  responseChallenge,
  inspectVerificationDocument,
  type SourceBrowserExecutor,
  type SourceBrowserInput,
  type BrowserNetworkResponse,
  type NetworkResponse,
} from '@hentai-park/source-host';
import { toAbortError } from '@hentai-park/source-contract';
import {
  // 全局释放后回收无人使用的浏览器，避免进程等待空闲超时。
  closeIdleSharedBrowsers,
  // 为文档和媒体请求创建受网络策略约束的上下文。
  createGuardedContext,
  // 记录执行器持有的页面及其关闭接口。
  type GuardedPageContext,
  type GuardedContextOptions,
} from './guarded-context.js';
import { confirmPage, browserOperationError, matchesBirthSubmission } from './confirmation.js';
import type { Response } from 'playwright';
import { waitForChallenge, challengeFailure } from './challenge.js';

type RequestHandlers = {
  prepare: NonNullable<GuardedContextOptions['prepareRequest']>;
  response: (request: { url: string; method?: string }, response: NetworkResponse) => Promise<void>;
};

const maxDocumentSessions = 8;
const maxResourceSessions = 4;
const idleSessionMs = 60_000;

type BrowserDocSession = {
  guarded: GuardedPageContext;
  handlers: RequestHandlers;
  signature: string;
  cookies: string;
  restoreCookies?: boolean;
  confirmationReady?: boolean;
  idle?: ReturnType<typeof setTimeout>;
  busy: boolean;
};

type ResourceFetchSession = {
  key: string;
  source: string;
  originHref: string;
  imageSession: boolean;
  guarded: GuardedPageContext;
  resourceUrls: Set<string>;
  inFlightHeaders: Map<string, Record<string, string>>;
  inFlightCaptured: Map<string, NetworkResponse>;
  activeCount: number;
  idle?: ReturnType<typeof setTimeout>;
  readyPromise?: Promise<void>;
};

const cookieKey = (cookies: SourceBrowserInput['cookies']) =>
  JSON.stringify(
    cookies
      .map((c) => [c.domain, c.path, c.name, c.value, Math.floor(c.expires), c.httpOnly, c.secure, c.sameSite ?? 'Lax'])
      .sort((a, b) => JSON.stringify(a).localeCompare(JSON.stringify(b))),
  );

const failure = (code: string) =>
  Object.assign(new Error('Browser network request failed'), { code, retryable: ['NETWORK', 'TIMEOUT', 'RATE_LIMITED'].includes(code) });

function retryAfterDeadline(value: string | undefined) {
  const text = value?.trim();
  if (!text) return;
  const now = Date.now();
  const until = /^\d+$/.test(text) ? now + Number(text) * 1000 :
    text.endsWith(' GMT') ? Date.parse(text) : NaN;
  if (Number.isFinite(until) && until > now) return Math.min(until, now + 10 * 60_000);
}

const operationError = (error: unknown, guarded?: GuardedPageContext) => {
  const code = error && typeof error === 'object' && 'code' in error ? String(error.code) : '';
  return ['CLOUDFLARE', 'VERIFICATION_REQUIRED', 'BLOCKED', 'HTTP', 'CANCELLED', 'TIMEOUT'].includes(code)
    ? browserOperationError(error)
    : (guarded?.lastError ?? browserOperationError(error));
};

export class BrowserNetworkExecutor implements SourceBrowserExecutor {
  private readonly contexts = new Map<GuardedPageContext, string>();
  private readonly pending = new Map<AbortController, string>();
  private readonly sessions = new Map<string, BrowserDocSession>();
  private readonly resourceSessions = new Map<string, ResourceFetchSession>();
  private readonly resourceInitLocks = new Map<string, Promise<ResourceFetchSession>>();
  private readonly documents = new BrowserDocumentQueue();
  private readonly readLimits = new Map<string, { source: string; until: number }>();
  private creatingSessions = 0;

  constructor(
    private readonly options: {
      executablePath?: string;
      adultConfirmed?: () => boolean;
      lookup?: typeof dns.lookup;
      transport?: (request: import('@hentai-park/source-host').NetworkRequest, domains: string[]) => Promise<NetworkResponse>;
    } = {},
  ) {}

  async request(input: SourceBrowserInput): Promise<BrowserNetworkResponse> {
    const abort = new AbortController();
    const signal = AbortSignal.any([
      abort.signal,
      AbortSignal.timeout(45000),
      ...(input.request.signal ? [input.request.signal] : []),
    ]);
    this.pending.set(abort, input.source);

    try {
      if (signal.aborted) throw toAbortError(signal);
      if (input.resource) return await this.executeResource(input, signal);
      // 独立使用执行器时也要保护页面，不能让两个导航同时占用一个标签页。
      return await this.documents.run(input.source, signal, () => this.executeDocument(input, signal));
    } finally {
      this.pending.delete(abort);
    }
  }

  private async retire(source: string, session: BrowserDocSession) {
    if (this.sessions.get(source) === session) this.sessions.delete(source);
    clearTimeout(session.idle);
    await session.guarded.close();
  }

  private async retireResourceSession(key: string, session: ResourceFetchSession) {
    if (this.resourceSessions.get(key) === session) this.resourceSessions.delete(key);
    clearTimeout(session.idle);
    this.contexts.delete(session.guarded);
    await session.guarded.close();
  }

  /**
   * Persistent per-source pooled browser context for `imageNetwork.mode: 'browser'` and `media.mode: 'browser'`.
   * Reuses a single warmed-up page for hundreds of concurrent image / HLS TS segment fetches (aligned with Android BrowserMedia),
   * eliminating per-image / per-segment Chromium cold launches!
   */
  private async executeResource(
    input: SourceBrowserInput,
    signal: AbortSignal,
  ): Promise<NetworkResponse & { cookies?: SourceBrowserInput['cookies'] }> {
    const { manifest, request } = input;
    const lookup = this.options.lookup ?? dns.lookup;
    const allowedResourceDomains =
      input.image || input.session === true
        ? undefined
        : [...manifest.domains, ...(manifest.media?.domains ?? []), ...(manifest.imageNetwork?.domains ?? [])];
    const target = (await validateNetworkUrl(request.url, allowedResourceDomains, lookup)).target;
    const homepage = new URL(manifest.homepage);
    const fallbackOrigin = hostAllowed(homepage.hostname, manifest.domains)
      ? homepage.href
      : 'https://' + manifest.domains[0]!.replace(/^\*\./, '') + '/';
    const originDomains = input.image ? [...manifest.domains, ...(manifest.imageNetwork?.domains ?? [])] : manifest.domains;
    const origin = (
      await validateNetworkUrl(
        request.origin ?? (input.image ? manifest.imageNetwork?.origin : manifest.media?.origin) ?? fallbackOrigin,
        originDomains,
        lookup,
      )
    ).target;

    const imageSession =
      input.image === true &&
      manifest.imageNetwork?.mode === 'browser' &&
      typeof manifest.imageNetwork.origin === 'string' &&
      new URL(manifest.imageNetwork.origin).origin === origin.origin &&
      target.origin === origin.origin &&
      hostAllowed(origin.hostname, manifest.domains);

    // 同源封面凭据更换后，旧请求可以自然结束，新请求不能借用旧账号页面。
    const partition = imageSession ? createHash('sha256').update(cookieKey(input.cookies)).digest('hex') : 'anon';
    const poolKey = JSON.stringify([input.source, origin.href, input.image === true, input.session === true, partition]);

    const getOrCreateSession = async (): Promise<ResourceFetchSession> => {
      const existing = this.resourceSessions.get(poolKey);
      if (existing && !existing.guarded.page.isClosed()) {
        clearTimeout(existing.idle);
        existing.idle = undefined;
        return existing;
      }
      if (existing) await this.retireResourceSession(poolKey, existing);
      const pendingInit = this.resourceInitLocks.get(poolKey);
      if (pendingInit) return pendingInit;

      const initPromise = (async (): Promise<ResourceFetchSession> => {
        if (this.resourceSessions.size + this.resourceInitLocks.size >= maxResourceSessions) {
          const idle = [...this.resourceSessions].find(([, value]) => value.idle && value.activeCount === 0);
          if (idle) await this.retireResourceSession(...idle);
        }
        const resourceUrls = new Set<string>();
        const inFlightHeaders = new Map<string, Record<string, string>>();
        const inFlightCaptured = new Map<string, NetworkResponse>();

        const prepareRequest = async (raw: import('@hentai-park/source-host').NetworkRequest) => {
          const headers = { ...raw.headers };
          const custom = inFlightHeaders.get(raw.url);
          if (custom) Object.assign(headers, custom);
          const same = imageSession && new URL(raw.url).origin === origin.origin;
          for (const name of Object.keys(headers)) {
            const lower = name.toLowerCase();
            if (['authorization', 'proxy-authorization'].includes(lower) || (lower === 'cookie' && !same) || (lower.startsWith('x-') && !same)) {
              delete headers[name];
            }
          }
          return headers;
        };

        const responseReceived = async (raw: { url: string; method?: string }, response: NetworkResponse) => {
          if ([301, 302, 303, 307, 308].includes(response.status) && response.headers.location) {
            const next = new URL(response.headers.location, response.url || raw.url);
            await validateNetworkUrl(next.href, allowedResourceDomains, lookup);
            resourceUrls.add(next.href);
            const prevHeaders = inFlightHeaders.get(raw.url);
            if (prevHeaders) inFlightHeaders.set(next.href, prevHeaders);
          } else if (resourceUrls.has(raw.url)) {
            inFlightCaptured.set(raw.url, response);
          }
        };

        const guarded = await createGuardedContext({
          slotSignal: signal,
          domains: manifest.domains,
          navigationDomains: originDomains,
          frameDomains: [...(manifest.frameDomains ?? []), 'challenges.cloudflare.com'],
          resourceDomains: [...(manifest.media?.domains ?? []), ...(manifest.imageNetwork?.domains ?? [])],
          resourceUrls,
          relaxStaticSubresources: true,
          cookies: imageSession ? input.cookies : [],
          executablePath: this.options.executablePath,
          lookup,
          browserNetwork: !this.options.transport,
          prepareRequest,
          response: responseReceived,
          transport: this.options.transport,
        });

        this.contexts.set(guarded, input.source);
        let docResponse: Response | undefined;
        const onRes = (res: Response) => {
          if (res.request().isNavigationRequest() && res.frame() === guarded.page.mainFrame()) docResponse = res;
        };
        guarded.page.on('response', onRes);
        const cancel = () => { void guarded.close().catch(() => {}); };
        signal.addEventListener('abort', cancel, { once: true });
        try {
          signal.throwIfAborted();
          const deadline = Date.now() + 25000;
          await guarded.page.goto(origin.href, { waitUntil: 'domcontentloaded', timeout: 25000 });
          await waitForChallenge(guarded.page, () => docResponse, signal, 'bootstrap', deadline);
          signal.throwIfAborted();
        } catch (err) {
          this.contexts.delete(guarded);
          await guarded.close();
          throw signal.aborted ? toAbortError(signal) : err;
        } finally {
          signal.removeEventListener('abort', cancel);
          guarded.page.off('response', onRes);
        }

        const created: ResourceFetchSession = {
          key: poolKey,
          source: input.source,
          originHref: origin.href,
          imageSession,
          guarded,
          resourceUrls,
          inFlightHeaders,
          inFlightCaptured,
          activeCount: 0,
        };
        this.resourceSessions.set(poolKey, created);
        return created;
      })();

      this.resourceInitLocks.set(poolKey, initPromise);
      try {
        return await initPromise;
      } finally {
        this.resourceInitLocks.delete(poolKey);
      }
    };

    const resSession = await getOrCreateSession();
    resSession.activeCount++;
    resSession.resourceUrls.add(target.href);
    if (request.headers) resSession.inFlightHeaders.set(target.href, request.headers);

    try {
      signal.throwIfAborted();
      let response: NetworkResponse | undefined;
      try {
        response = await resSession.guarded.page.evaluate(
          async (data) => {
            const result = await fetch(data.url, {
              method: data.method,
              headers: data.headers,
              credentials: data.imageSession ? 'same-origin' : 'omit',
              redirect: 'follow',
            });
            const bytes = new Uint8Array(await result.arrayBuffer());
            if (bytes.length > 32 * 1024 * 1024) throw Error('response exceeds limit');
            let body = '';
            for (let i = 0; i < bytes.length; i += 16384) {
              body += String.fromCharCode(...bytes.subarray(i, i + 16384));
            }
            return {
              status: result.status,
              headers: Object.fromEntries(result.headers.entries()),
              body: btoa(body),
              url: result.url,
            };
          },
          {
            url: target.href,
            method: request.method ?? 'GET',
            headers: request.headers,
            imageSession,
          },
        );
      } catch (error) {
        const captured = resSession.inFlightCaptured.get(target.href);
        if (
          !captured ||
          (error && typeof error === 'object' && 'code' in error && ['CLOUDFLARE', 'BLOCKED'].includes(String(error.code)))
        ) {
          throw operationError(error, resSession.guarded);
        }
        response = captured;
      }

      if (!response) throw resSession.guarded.lastError ?? failure('NETWORK');
      const remaining = responseChallenge({
        ...response,
        body: Buffer.from(response.body, 'base64').toString('utf8').slice(0, 4096),
      });
      if (remaining) {
        await this.retireResourceSession(poolKey, resSession);
        throw challengeFailure(remaining, 'completed-document');
      }
      await validateNetworkUrl(response.url, allowedResourceDomains, lookup);
      const success = response.status >= 200 && response.status < 300;
      if (!success && imageSession) await this.retireResourceSession(poolKey, resSession);
      const cookies = imageSession && success
        ? (await resSession.guarded.context.cookies([origin.href])).filter((cookie) =>
            hostAllowed(cookie.domain.replace(/^\./, ''), manifest.domains),
          )
        : undefined;
      return {
        ...response,
        body: request.responseType === 'base64' ? response.body : Buffer.from(response.body, 'base64').toString('utf8'),
        ...(cookies ? { cookies } : {}),
      };
    } catch (error) {
      throw signal.aborted ? toAbortError(signal) : operationError(error, resSession.guarded);
    } finally {
      resSession.inFlightHeaders.delete(target.href);
      resSession.inFlightCaptured.delete(target.href);
      resSession.resourceUrls.delete(target.href);
      resSession.activeCount = Math.max(0, resSession.activeCount - 1);
      if (resSession.activeCount === 0 && this.resourceSessions.get(poolKey) === resSession) {
        if (this.resourceSessions.size > maxResourceSessions || resSession.guarded.page.isClosed()) {
          await this.retireResourceSession(poolKey, resSession);
        } else {
          this.resourceSessions.delete(poolKey);
          this.resourceSessions.set(poolKey, resSession);
          resSession.idle = setTimeout(() => {
            if (resSession.activeCount === 0 && this.resourceSessions.get(poolKey) === resSession) {
              void this.retireResourceSession(poolKey, resSession).catch(() => {});
            }
          }, idleSessionMs);
          resSession.idle.unref();
        }
      }
    }
  }

  // 只运行一次原始 GET。重新导航以获取真实的业务响应，绝不直接返回人工操作后的落地页。
  async resumeVerifiedRead(input: SourceBrowserInput, guarded: GuardedPageContext, lifetime: AbortSignal) {
    const { request } = input;
    if (input.resource || (request.method ?? 'GET').toUpperCase() !== 'GET' ||
        request.body != null || request.bodyBase64 != null || request.connectAddress || !guarded.resumeRead) {
      throw failure('BLOCKED');
    }
    const signal = AbortSignal.any([lifetime, AbortSignal.timeout(45000), ...(request.signal ? [request.signal] : [])]);
    signal.throwIfAborted();
    return this.executeDocument(input, signal, guarded);
  }

  private async executeDocument(
    input: SourceBrowserInput,
    signal: AbortSignal,
    verified?: GuardedPageContext,
  ): Promise<BrowserNetworkResponse> {
    const { manifest, request } = input;
    const lookup = this.options.lookup ?? dns.lookup;
    const target = (await validateNetworkUrl(request.url, manifest.domains, lookup)).target;
    const read = !verified && ['GET', 'HEAD'].includes((request.method ?? 'GET').toUpperCase()) &&
      request.body == null && request.bodyBase64 == null;
    const limitKey = JSON.stringify([input.source, target.origin]);
    if (read) {
      const limit = this.readLimits.get(limitKey);
      if (limit && limit.until > Date.now()) throw failure('RATE_LIMITED');
      if (limit) this.readLimits.delete(limitKey);
    }
    const homepage = new URL(manifest.homepage);
    const fallbackOrigin = hostAllowed(homepage.hostname, manifest.domains)
      ? homepage.href
      : 'https://' + manifest.domains[0]!.replace(/^\*\./, '') + '/';
    const origin = (
      await validateNetworkUrl(request.origin ?? manifest.network?.origin ?? fallbackOrigin, manifest.domains, lookup)
    ).target;

    const confirmation = manifest.network?.confirmation;
    const documentRequest =
      target.origin === origin.origin &&
      (request.method ?? 'GET').toUpperCase() === 'GET' &&
      request.body === undefined &&
      request.bodyBase64 === undefined &&
      request.responseType !== 'base64' &&
      Object.entries(request.headers ?? {}).every(
        ([name, value]) =>
          ['user-agent', 'cookie', 'referer', 'accept-encoding'].includes(name.toLowerCase()) ||
          (name.toLowerCase() === 'accept' && value.toLowerCase().includes('text/html')),
      );

    if (request.followRedirects === false) throw failure('CONFIG');
    if (request.bodyBase64 !== undefined || (request.body !== undefined && Buffer.byteLength(request.body) > 2 * 1024 * 1024)) {
      throw failure('CONFIG');
    }

    let guarded = verified;
    let fetching = false;
    let applied = false;
    let expected = target.href;
    let expectedMethod = (request.method ?? 'GET').toUpperCase();
    let session: BrowserDocSession | undefined;
    let succeeded = false;
    let reserved = false;
    let onResponse: ((response: Response) => void) | undefined;
    let permittedForm: string | undefined;

    const cancel = () => {
      if (session) void this.retire(input.source, session).catch(() => {});
      else void guarded?.close().catch(() => {});
    };

    try {
      const prepareRequest: RequestHandlers['prepare'] = async (raw, source) => {
        if (confirmation?.auto?.birthDate && documentRequest && !['GET', 'HEAD'].includes(raw.method ?? 'GET')) {
          if (!matchesBirthSubmission(source, permittedForm) || !this.options.adultConfirmed?.() || signal.aborted) {
            throw failure('BLOCKED');
          }
          permittedForm = undefined;
        }
        const active = (fetching || documentRequest) && raw.url === expected && (raw.method ?? 'GET') === expectedMethod;
        const headers = { ...raw.headers };
        if (active && !applied) {
          Object.assign(headers, request.headers ?? {});
          applied = true;
        }
        return headers;
      };
      const responseReceived = async (raw: { url: string; method?: string }, response: NetworkResponse) => {
        if ((fetching || documentRequest) && raw.url === expected && (raw.method ?? 'GET') === expectedMethod) {
          if ([301, 302, 303, 307, 308].includes(response.status) && response.headers.location) {
            const next = new URL(response.headers.location, response.url || raw.url);
            await validateNetworkUrl(next.href, manifest.domains, lookup);
            expected = next.href;
            if ((response.status === 303 && expectedMethod !== 'HEAD') || ([301, 302].includes(response.status) && expectedMethod === 'POST')) {
              expectedMethod = 'GET';
            }
          }
        }
      };

      const signature = JSON.stringify([manifest, origin.href]);
      const handlers: RequestHandlers = { prepare: prepareRequest, response: responseReceived };
      let reuseDocument = false;

      if (verified) {
        verified.resumeRead!([...(manifest.frameDomains ?? []), 'challenges.cloudflare.com'], {
          prepareRequest, response: responseReceived,
        });
      }
      session = verified ? undefined : this.sessions.get(input.source);
      if (session && (session.signature !== signature || session.cookies !== cookieKey(input.cookies) || session.guarded.page.isClosed())) {
        await this.retire(input.source, session);
        session = undefined;
      }
      if (session) {
        clearTimeout(session.idle);
        session.busy = true;
        session.handlers.prepare = prepareRequest;
        session.handlers.response = responseReceived;
        guarded = session.guarded;
        guarded.resetError();
        if (session.restoreCookies) {
          // 宿主可能收紧 Secure 属性或合并同名条目。先停止旧文档，再用已确认的快照替换。
          signal.throwIfAborted();
          await guarded.page.goto('about:blank', { waitUntil: 'commit', timeout: 2000 });
          await guarded.context.clearCookies();
          if (input.cookies.length) await guarded.context.addCookies(input.cookies);
          session.restoreCookies = false;
        } else {
          reuseDocument = !confirmation && new URL(guarded.page.url()).origin === origin.origin;
        }
      } else if (!verified && this.sessions.size + this.creatingSessions >= maxDocumentSessions) {
        const idle = [...this.sessions].find(([, value]) => !value.busy);
        if (idle) await this.retire(...idle);
      }
      if (!verified && !session) {
        this.creatingSessions++;
        reserved = true;
      }

      if (!guarded) {
        guarded = await createGuardedContext({
          slotSignal: signal,
          domains: manifest.domains,
          navigationDomains: manifest.domains,
          frameDomains: [...(manifest.frameDomains ?? []), 'challenges.cloudflare.com'],
          // Native confirmation forms do not need third-party analytics or media.
          relaxStaticSubresources: !confirmation?.auto?.birthDate,
          cookies: input.cookies,
          executablePath: this.options.executablePath,
          lookup,
          browserNetwork: !this.options.transport,
          prepareRequest: (raw, source) => handlers.prepare(raw, source),
          response: (raw, res) => handlers.response(raw, res),
          transport: this.options.transport,
        });
      }
      if (!verified && !session) {
        session = { guarded, handlers, signature, cookies: cookieKey(input.cookies), busy: true };
        this.sessions.set(input.source, session);
      }
      if (reserved) {
        this.creatingSessions--;
        reserved = false;
      }
      signal.addEventListener('abort', cancel, { once: true });
      signal.throwIfAborted();
      this.contexts.set(guarded, input.source);

      let documentResponse: Response | undefined;
      onResponse = (response) => {
        if (response.request().isNavigationRequest() && response.frame() === guarded!.page.mainFrame()) {
          documentResponse = response;
        }
      };
      guarded.page.on('response', onResponse);

      // 上次同源文档已完成确认且目标仍携带全部必要 Cookie 时，不重复加载首页。
      // 目标页自身仍须通过验证、确认层、正文和必要 Cookie 检查。
      let confirmedSession = false;
      const requiredCookies = confirmation?.requiredCookies;
      if (documentRequest && session?.confirmationReady && requiredCookies?.length) {
        const active = await guarded.context.cookies([target.href]);
        confirmedSession = requiredCookies.every(name => active.some(cookie => cookie.name === name && cookie.value));
      }
      const bootstrap = documentRequest && (!confirmation || verified || confirmedSession || confirmation.auto?.birthDate) ? target : origin;
      let documentContext = !reuseDocument && documentRequest && target.href === bootstrap.href;
      fetching = documentContext;
      const deadline = Date.now() + 30000;
      if (!reuseDocument) {
        await guarded.page.goto(bootstrap.href, {
          waitUntil: 'domcontentloaded',
          timeout: Math.max(1, deadline - Date.now()),
        });
        await waitForChallenge(guarded.page, () => documentResponse, signal, 'bootstrap', deadline, request.challengeDeadlineAt, request.reportStage, confirmation?.readySelector);
      }

      let confirmedOrigin = false;
      let confirmationReady = false;
      let submissions = 0;
      let submittedDocument: number | undefined;
      let receiptAction: string | undefined;
      let returned = false;
      const confirmDocument = async () => {
        if (confirmation) {
          let observedUntil: number | undefined;
          let gateSeen = false;
          const maxSubmissions = confirmation.auto?.birthDate ? 1 : 4;
          const budget = confirmation.auto?.questionnaire ? 24000 : 18000;
          let stable: { url: string; documentId: number; since: number } | undefined;
          const required = confirmation.requiredCookies ?? [];
          for (;;) {
            signal.throwIfAborted();
            if (observedUntil && Date.now() >= Math.min(deadline, observedUntil)) throw failure('VERIFICATION_REQUIRED');
            await waitForChallenge(guarded!.page, () => documentResponse, signal, 'confirmation', deadline, request.challengeDeadlineAt, request.reportStage, confirmation?.readySelector);
            const page = guarded!.page;
            const canAct = !verified && documentRequest && documentResponse?.status() === 200 &&
              this.options.adultConfirmed?.() === true && submissions < maxSubmissions;
            const state = await confirmPage(page, confirmation, origin.href, canAct,
              Math.max(1, Math.min(deadline, observedUntil ?? deadline) - Date.now()), submittedDocument,
              action => { permittedForm = action; });
            if (!state.valid) throw failure('VERIFICATION_REQUIRED');
            if (state.receipt) {
              if (returned || !receiptAction || page.url() !== receiptAction || documentResponse?.status() !== 200 ||
                  documentResponse.request().method() !== 'POST') throw failure('VERIFICATION_REQUIRED');
              returned = true;
              stable = undefined;
              await page.goto(target.href, {waitUntil: 'domcontentloaded', timeout: Math.max(1, deadline - Date.now())});
              continue;
            }
            if (state.gate) observedUntil ??= Date.now() + (canAct && confirmation.auto ? budget : 4000);
            if (state.gate && !gateSeen) request.reportStage?.('confirmation');
            gateSeen = gateSeen || state.gate;
            // 与挑战页相同，仅在确实能看到确认层时提前回传给业务调用。
            if (state.gate && request.challengeDeadlineAt && Date.now() >= request.challengeDeadlineAt - 1000) {
              throw failure('VERIFICATION_REQUIRED');
            }
            // 页面与 Cookie 可能先后就绪。同址刷新也要重新计时，不重复执行确认操作。
            if (state.gate || !state.ready) stable = undefined;
            if (state.acted) {
              submissions++;
              submittedDocument = state.documentId;
              receiptAction = state.formAction;
            }
            if (!state.gate && state.ready && (gateSeen || required.length)) {
              const url = guarded!.page.url();
              const cookies = await guarded!.context.cookies([target.href]);
              const now = Date.now();
              signal.throwIfAborted();
              if (now >= Math.min(deadline, request.challengeDeadlineAt ?? deadline)) throw failure('VERIFICATION_REQUIRED');
              if (url !== guarded!.page.url() || documentResponse?.status() !== 200 ||
                  required.some((name) => !cookies.some((cookie) => cookie.name === name && cookie.value))) {
                stable = undefined;
              } else if (stable?.url !== url || stable.documentId !== state.documentId) {
                stable = { url, documentId: state.documentId!, since: now };
              }
              if (!stable || now - stable.since < 500) {
                await new Promise((resolve) => setTimeout(resolve, 100));
                continue;
              }
            }
            if (!state.gate && !state.loading) {
              if (documentContext) {
                // A 200 POST or an in-place update cannot stand in for the original GET.
                const needsRead = receiptAction && !permittedForm && !returned &&
                  (state.documentId === submittedDocument || documentResponse?.request().method() === 'POST');
                if (state.ready && gateSeen && submissions > 0 && (needsRead || page.url() !== target.href)) {
                  if (returned) throw failure('VERIFICATION_REQUIRED');
                  returned = true;
                  stable = undefined;
                  await page.goto(target.href, {waitUntil: 'domcontentloaded', timeout: Math.max(1, deadline - Date.now())});
                  continue;
                }
                const html = await guarded!.page.evaluate(() => document.contentType === 'text/html');
                if (state.ready || (!gateSeen && (confirmedOrigin || !html || (documentResponse?.status() ?? 200) >= 400))) {
                  if (gateSeen && state.ready) request.reportStage?.('resuming');
                  confirmationReady = state.ready && html && required.length > 0;
                  break;
                }
              } else if (state.ready || !gateSeen) {
                if (gateSeen && state.ready) request.reportStage?.('resuming');
                if (!documentRequest) break;
                if (state.ready) {
                  const cookies = await guarded!.context.cookies([target.href]);
                  confirmedOrigin = (confirmation.requiredCookies ?? []).every((name) =>
                    cookies.some((cookie) => cookie.name === name && cookie.value),
                  );
                }
                documentContext = true;
                fetching = true;
                observedUntil = undefined;
                gateSeen = false;
                if (guarded!.page.url() !== target.href) {
                  await guarded!.page.goto(target.href, {
                    waitUntil: 'domcontentloaded',
                    timeout: Math.max(1, deadline - Date.now()),
                  });
                }
                await waitForChallenge(guarded!.page, () => documentResponse, signal, 'target-document', deadline, request.challengeDeadlineAt, request.reportStage, confirmation.readySelector);
                continue;
              }
            }
            if (Date.now() >= Math.min(deadline, observedUntil ?? deadline)) throw failure('VERIFICATION_REQUIRED');
            await new Promise((resolve) => setTimeout(resolve, 100));
          }
          if (documentContext || gateSeen) {
            const cookies = await guarded!.context.cookies([target.href]);
            if ((confirmation.requiredCookies ?? []).some((name) => !cookies.some((cookie) => cookie.name === name && cookie.value))) {
              throw failure('VERIFICATION_REQUIRED');
            }
          }
        }
      };

      if (documentRequest && !confirmation && !reuseDocument) {
        documentContext = true;
        fetching = true;
        if (guarded.page.url() !== target.href) {
          await guarded.page.goto(target.href, {
            waitUntil: 'domcontentloaded',
            timeout: Math.max(1, deadline - Date.now()),
          });
        }
        await waitForChallenge(guarded.page, () => documentResponse, signal, 'target-document', deadline, request.challengeDeadlineAt, request.reportStage);
      }
      await confirmDocument();
      permittedForm = undefined;

      const readDocument = async (): Promise<NetworkResponse & { embedded?: boolean }> => {
        if (!documentResponse) throw guarded!.lastError ?? failure('NETWORK');
        const navigation = documentResponse;
        const current = await guarded!.page.evaluate(inspectVerificationDocument, { readySelector: confirmation?.readySelector });
        if (navigation !== documentResponse || current.url !== navigation.url()) throw guarded!.lastError ?? failure('NETWORK');
        const headers = await documentResponse.allHeaders();
        delete headers['content-length'];
        delete headers['content-encoding'];
        const body = current.type === 'text/html' ? Buffer.from(current.html) : await navigation.body();
        if (body.length > 32 * 1024 * 1024) throw failure('PARSE');
        return { status: navigation.status(), headers, body: body.toString('base64'), url: current.url, embedded: current.embedded };
      };

      let response: NetworkResponse | undefined;
      if (documentContext) {
        response = await readDocument();
      } else {
        fetching = true;
        const fetchTarget = () =>
          guarded!.page.evaluate(
            async (data) => {
              const result = await fetch(data.url, {
                method: data.method,
                headers: data.headers,
                body: data.body,
                credentials: 'include',
                redirect: 'follow',
              });
              const bytes = new Uint8Array(await result.arrayBuffer());
              if (bytes.length > 32 * 1024 * 1024) throw Error('response exceeds limit');
              let body = '';
              for (let i = 0; i < bytes.length; i += 16384) {
                body += String.fromCharCode(...bytes.subarray(i, i + 16384));
              }
              let gate = false;
              let hiddenGate = false;
              if (data.confirmationSelector && /^text\/html\b/i.test(result.headers.get('content-type') ?? '')) {
                const doc = new DOMParser().parseFromString(new TextDecoder().decode(bytes), 'text/html');
                const gates = Array.from(doc.querySelectorAll<HTMLElement>(data.confirmationSelector));
                hiddenGate = gates.length > 0 && Boolean(data.readySelector && doc.querySelector(data.readySelector)) &&
                  gates.every((el) => el.closest('[hidden]') || el.style.display === 'none');
                gate = gates.length > 0 && !hiddenGate;
              }
              return {
                status: result.status,
                headers: Object.fromEntries(result.headers.entries()),
                body: btoa(body),
                url: result.url,
                gate,
                hiddenGate,
              };
            },
            {
              url: target.href,
              method: request.method ?? 'GET',
              headers: request.headers,
              body: request.body,
              confirmationSelector: confirmation?.selector,
              readySelector: confirmation?.readySelector,
            },
          );
        response = await fetchTarget();
        const classify = () => responseChallenge({ ...response!, readySelector: confirmation?.readySelector, body: Buffer.from(response!.body, 'base64').toString('utf8') });
        const challenge = classify();
        const gate = (response as NetworkResponse & { gate?: boolean }).gate;
        if (challenge || gate) {
          const method = (request.method ?? 'GET').toUpperCase();
          const safe =
            request.bodyBase64 === undefined &&
            ((['GET', 'HEAD'].includes(method) && request.body === undefined) ||
              (method === 'POST' && request.readOnly === true && typeof request.body === 'string' && Buffer.byteLength(request.body) <= 2 * 1024 * 1024));
          if (challenge === 'BLOCKED' || !safe) throw challengeFailure(challenge ?? 'VERIFICATION_REQUIRED', 'target-response');
          request.reportStage?.(challenge ? 'challenge' : 'confirmation');
          await guarded.page.goto(target.href, {
            waitUntil: 'domcontentloaded',
            timeout: Math.max(1, deadline - Date.now()),
          });
          await waitForChallenge(guarded.page, () => documentResponse, signal, 'target-recovery', deadline, request.challengeDeadlineAt, request.reportStage, confirmation?.readySelector);
          documentContext = true;
          await confirmDocument();
          if (signal.aborted) throw toAbortError(signal);
          request.reportStage?.('resuming');
          response = documentRequest ? await readDocument() : await fetchTarget();
          const repeated = classify();
          if (repeated) throw challengeFailure(repeated, 'target-replay');
        }
        if ((response as NetworkResponse & { gate?: boolean }).gate) throw failure('VERIFICATION_REQUIRED');
        if ((response as NetworkResponse & { hiddenGate?: boolean }).hiddenGate && confirmation?.requiredCookies?.length) {
          const active = await guarded.context.cookies([response.url]);
          if (confirmation.requiredCookies.some((name) => !active.some((cookie) => cookie.name === name && cookie.value))) {
            throw failure('VERIFICATION_REQUIRED');
          }
        }
      }

      if (!response) throw guarded.lastError ?? failure('NETWORK');
      const remaining = responseChallenge({ ...response, readySelector: confirmation?.readySelector, body: Buffer.from(response.body, 'base64').toString('utf8') });
      if (remaining) throw challengeFailure(remaining, 'completed-document');
      const final = await validateNetworkUrl(response.url, manifest.domains, lookup);
      // 首次限流仍将原响应交给插件。后续同站同源读取遵守服务器给出的时间，不自动重放。
      if (read && response.status === 429 && final.target.origin === target.origin && !signal.aborted) {
        const until = retryAfterDeadline(response.headers['retry-after']);
        if (until) {
          if (this.readLimits.size >= 64) this.readLimits.delete(this.readLimits.keys().next().value!);
          this.readLimits.set(limitKey, { source: input.source, until });
        }
      }
      const cookies = response.status >= 200 && response.status < 300
        ? (await guarded.context.cookies()).filter((cookie) =>
            hostAllowed(cookie.domain.replace(/^\./, ''), manifest.domains),
          )
        : undefined;
      let cookiesCommitted: BrowserNetworkResponse['cookiesCommitted'];
      if (session && cookies) {
        const completed = session;
        completed.confirmationReady = documentContext && confirmationReady && final.target.origin === origin.origin;
        const observed = cookieKey(cookies);
        completed.cookies = observed;
        cookiesCommitted = snapshot => {
          if (completed.busy || this.sessions.get(input.source) !== completed || completed.cookies !== observed) return;
          completed.cookies = cookieKey(snapshot);
          completed.restoreCookies = completed.cookies !== observed;
        };
      }
      succeeded = !!cookies;
      return {
        ...response,
        body: request.responseType === 'base64' ? response.body : Buffer.from(response.body, 'base64').toString('utf8'),
        cookies,
        cookiesCommitted,
      };
    } catch (error) {
      throw signal.aborted ? toAbortError(signal) : operationError(error, guarded);
    } finally {
      if (reserved) this.creatingSessions--;
      signal.removeEventListener('abort', cancel);
      if (guarded) {
        if (onResponse) guarded.page.off('response', onResponse);
        this.contexts.delete(guarded);
        if (session && succeeded && !signal.aborted && !guarded.page.isClosed() &&
            this.sessions.get(input.source) === session && this.sessions.size <= maxDocumentSessions) {
          session.busy = false;
          // 成功归还时移到末尾。容量不足时先释放最久未用的空闲页。
          this.sessions.delete(input.source);
          this.sessions.set(input.source, session);
          const returned = session;
          session.idle = setTimeout(() => {
            if (!returned.busy && this.sessions.get(input.source) === returned) {
              void this.retire(input.source, returned).catch(() => {});
            }
          }, idleSessionMs);
          session.idle.unref();
        } else if (session) {
          await this.retire(input.source, session);
        } else {
          await guarded.close();
        }
      }
    }
  }

  async dispose(source?: string) {
    for (const [key, limit] of this.readLimits) {
      if (source === undefined || limit.source === source) this.readLimits.delete(key);
    }
    for (const [controller, owner] of this.pending) {
      if (source === undefined || owner === source) controller.abort();
    }
    await Promise.all(
      [...this.sessions]
        .filter(([owner]) => source === undefined || owner === source)
        .map(([owner, session]) => this.retire(owner, session)),
    );
    await Promise.all(
      [...this.resourceSessions]
        .filter(([, session]) => source === undefined || session.source === source)
        .map(([key, session]) => this.retireResourceSession(key, session)),
    );
    await Promise.all(
      [...this.contexts]
        .filter(([, owner]) => source === undefined || owner === source)
        .map(async ([context]) => {
          this.contexts.delete(context);
          await context.close();
        }),
    );
    if (source === undefined) await closeIdleSharedBrowsers();
  }
}

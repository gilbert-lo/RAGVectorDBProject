/**
 * Client for the .NET RAG API (same origin: /api/*).
 * In development Vite proxies /api to the API (see vite.config.js).
 * All OpenAI / Qdrant credentials live on the server; the browser never sees them.
 * Errors are thrown as ApiError with a user-readable message taken from ProblemDetails.
 */

export class ApiError extends Error {
  /**
   * @param {string} message
   * @param {number} status
   * @param {object|null} details - parsed ProblemDetails body, if any
   */
  constructor(message, status, details = null) {
    super(message)
    this.name    = 'ApiError'
    this.status  = status
    this.details = details
  }
}

const API_DOWN_MESSAGE =
  'The API server is not responding. Make sure it is running (dotnet run in WebAPI).'

/** Build an ApiError from a failed response's status and body text. */
const toApiError = (status, text) => {
  let data = null
  try { data = text ? JSON.parse(text) : null } catch { /* non-JSON body */ }

  // Vite's proxy answers 5xx with a plain-text body when the API isn't running
  if (!data && status >= 500) return new ApiError(API_DOWN_MESSAGE, status)

  const validation = data?.errors ? Object.values(data.errors).flat().join(' ') : ''
  const message    = validation || data?.detail || data?.title || `Request failed (${status})`
  return new ApiError(message, status, data)
}

/** fetch() that turns network failures into a friendly ApiError. */
const send = async (path, init) => {
  try {
    return await fetch(`/api${path}`, init)
  } catch {
    throw new ApiError(API_DOWN_MESSAGE, 0)
  }
}

/**
 * JSON request/response helper.
 * @param {'GET'|'POST'|'DELETE'} method
 * @param {string} path - path under /api, e.g. '/health'
 * @param {object|FormData} [body]
 */
async function request(method, path, body) {
  const isForm = body instanceof FormData
  const res = await send(path, {
    method,
    headers: body && !isForm ? { 'Content-Type': 'application/json' } : undefined,
    body:    body ? (isForm ? body : JSON.stringify(body)) : undefined
  })

  const text = await res.text()
  if (!res.ok) throw toApiError(res.status, text)
  return text ? JSON.parse(text) : null
}

/**
 * POST that answers with Server-Sent Events. Calls onEvent(name, data) for each event.
 * Validation failures arrive as a normal ProblemDetails response before the stream starts.
 */
async function streamEvents(path, body, onEvent) {
  const res = await send(path, {
    method:  'POST',
    headers: { 'Content-Type': 'application/json' },
    body:    JSON.stringify(body)
  })

  if (!res.ok || !res.headers.get('content-type')?.includes('text/event-stream')) {
    throw toApiError(res.status, await res.text())
  }

  const reader = res.body.pipeThrough(new TextDecoderStream()).getReader()
  let buffer = ''
  for (;;) {
    const { value, done } = await reader.read()
    if (done) break
    buffer += value

    let boundary
    while ((boundary = buffer.indexOf('\n\n')) >= 0) {
      const block = buffer.slice(0, boundary)
      buffer = buffer.slice(boundary + 2)

      let name = 'message'
      let data = ''
      for (const line of block.split('\n')) {
        if (line.startsWith('event: ')) name = line.slice(7)
        else if (line.startsWith('data: ')) data += line.slice(6)
      }
      if (data) onEvent(name, JSON.parse(data))
    }
  }
}

export const api = {
  /**
   * @returns {Promise<{ status: 'ok'|'degraded',
   *   openAi: { configured: boolean },
   *   vectorStore: { configured: boolean, status: 'connected'|'unauthorized'|'disconnected'|'not-configured',
   *                  provider: string, collection: string, collectionExists: boolean, message: string|null } }>}
   */
  health: () => request('GET', '/health'),

  // ─── Stage 1: load ──────────────────────────────────────────────────────

  /**
   * Upload files; the server parses them and opens an ingestion session.
   * @param {File[]} files
   * @returns {Promise<{ sessionId: string,
   *   documents: { pageContent: string, metadata: object }[],
   *   files: { name: string, size: number, type: string, pageCount: number, docCount: number }[] }>}
   */
  uploadDocuments: (files) => {
    const form = new FormData()
    for (const file of files) form.append('files', file, file.name)
    return request('POST', '/documents', form)
  },

  // ─── Stage 2: chunk ─────────────────────────────────────────────────────

  /** @returns {Promise<{ totalChunks: number, avgChunkSize: number, chunks: { pageContent: string, metadata: object }[] }>} */
  previewChunks: (sessionId, chunkSize, chunkOverlap) =>
    request('POST', `/sessions/${encodeURIComponent(sessionId)}/chunks/preview`, { chunkSize, chunkOverlap }),

  /** Chunk and keep the chunks on the server, ready to embed. Same response shape as previewChunks (all chunks). */
  createChunks: (sessionId, chunkSize, chunkOverlap) =>
    request('POST', `/sessions/${encodeURIComponent(sessionId)}/chunks`, { chunkSize, chunkOverlap }),

  // ─── Stage 3: embed + collection management ─────────────────────────────

  /**
   * Embed the session's chunks into the collection, reporting progress, then regenerate the profile.
   * @param {string} sessionId
   * @param {'replace'|'append'} mode - replace = rebuild collection; append = add/replace per file
   * @param {(p: { current: number, total: number }) => void} onProgress
   * @param {(message: string) => void} [onStatus] - e.g. "Generating knowledge base profile…"
   * @returns {Promise<{ added: string[], replaced: string[], count: number,
   *   profile: KnowledgeBaseProfile|null, profileWarning: string|null }>}
   */
  ingest: async (sessionId, mode, onProgress, onStatus) => {
    let result = null
    let failure = null

    await streamEvents('/collection/ingest', { sessionId, mode }, (name, data) => {
      if (name === 'progress') onProgress?.(data)
      else if (name === 'status') onStatus?.(data.message)
      else if (name === 'done') result = data
      else if (name === 'error') failure = new ApiError(data.message, data.status, data)
    })

    if (failure) throw failure
    if (!result) throw new ApiError('The connection to the server was lost before embedding finished.', 0)
    return result
  },

  /**
   * @typedef {{ description: string, keyTerms: string[], suggestedQuestions: string[],
   *             documents: string[], generatedAt: string }} KnowledgeBaseProfile
   * @returns {Promise<{ name: string, exists: boolean, count: number, sources: string[],
   *   profile: KnowledgeBaseProfile|null }>}
   */
  getCollection: () => request('GET', '/collection'),

  /** Regenerate the knowledge-base profile from the current documents. @returns {Promise<KnowledgeBaseProfile>} */
  regenerateProfile: () => request('POST', '/collection/profile'),

  /**
   * Remove one document's vectors (the profile is regenerated for what's left).
   * @returns {Promise<{ deleted: string, count: number, profile: KnowledgeBaseProfile|null, profileWarning: string|null }>}
   */
  deleteSource: (source) => request('DELETE', `/collection/sources?source=${encodeURIComponent(source)}`),

  /** Remove the whole collection. */
  deleteCollection: () => request('DELETE', '/collection'),

  // ─── Stage 5: query ─────────────────────────────────────────────────────

  /**
   * @param {string} question
   * @param {number} k - number of semantic results to retrieve
   * @param {{ role: 'user'|'assistant', content: string }[]} [history] - earlier turns, oldest first
   * @returns {Promise<{ answer: string, standaloneQuestion: string,
   *   context: { pageContent: string, metadata: object }[] }>}
   */
  query: (question, k, history = []) => request('POST', '/query', { question, k, history })
}

import { StrictMode, startTransition } from 'react'
import { createRoot } from 'react-dom/client'
import { MutationCache, QueryClient, QueryClientProvider, notifyManager } from '@tanstack/react-query'
import './index.css'
import { apiEnabled } from './api/config'
import { UNAUTHORIZED_EVENT } from './api/client'
import { hydrateFromApi, syncCollections, SYNC_ERROR_EVENT } from './api/collections'

// Arriving data re-renders pages in an interruptible, time-sliced transition rather
// than one long task, which keeps the page responsive while it fills in.
notifyManager.setBatchNotifyFunction((callback) => startTransition(callback))

const queryClient = new QueryClient({
  defaultOptions: { queries: { staleTime: 60_000, retry: false } },
  // With the backend on, every successful change sends the data it changed to the database.
  mutationCache: new MutationCache({ onSuccess: () => (apiEnabled ? syncCollections() : undefined) }),
})

if (apiEnabled) {
  // the session ended on the server (expired, or the person was deactivated): back to the sign-in page
  window.addEventListener(UNAUTHORIZED_EVENT, () => {
    if (!window.location.pathname.startsWith('/login')) window.location.replace('/login')
  })
  // a save the server refused is said on screen, so nobody believes a change was kept when it was not
  window.addEventListener(SYNC_ERROR_EVENT, (e) => {
    const { status } = (e as CustomEvent<{ name: string; status?: number }>).detail
    const text =
      status === 409
        ? 'Someone else saved this first. Reload the page and do it again. · حفظه شخص آخر أولاً. أعد تحميل الصفحة وكرّر.'
        : status === 403
          ? 'Your role cannot change this. · دورك لا يسمح بتغيير هذا.'
          : 'The change was not saved. Check the connection and try again. · لم يُحفظ التغيير. تحقق من الاتصال وحاول مجدداً.'
    void import('sonner').then(({ toast }) => toast.error(text))
  })
}

async function start() {
  // With the backend on, the data is loaded before the app starts, so every screen and store reads the database copy.
  if (apiEnabled) await hydrateFromApi()
  const { default: App } = await import('./App')
  createRoot(document.getElementById('root')!).render(
    <StrictMode>
      <QueryClientProvider client={queryClient}>
        <App />
      </QueryClientProvider>
    </StrictMode>,
  )
}

void start()

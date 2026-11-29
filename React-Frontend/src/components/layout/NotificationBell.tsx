import { useEffect, useState } from 'react'
import { Bell } from 'lucide-react'
import { useNavigate } from 'react-router-dom'
import { Button } from '@/components/ui/button'
import { Popover, PopoverContent, PopoverTrigger } from '@/components/ui/popover'
import { useI18n } from '@/i18n'
import { apiEnabled } from '@/api/config'
import { api } from '@/api/client'

export interface Notification {
  id: string
  kind: 'inbox_new' | 'overdue' | 'escalation' | 'daily_brief'
  text: { en: string; ar: string }
  target: string
  createdAt: string
  readAt?: string | null
}

/**
 * 29 Nov: the server's in-app notifications (new inbox rows, rows past their date, escalations to the CX manager, the 07:00 daily brief).
 * With the backend on only; refreshed every two minutes and when opened.
 */
export function NotificationBell() {
  const { t, L } = useI18n()
  const navigate = useNavigate()
  const [items, setItems] = useState<Notification[]>([])
  const [unread, setUnread] = useState(0)
  const [open, setOpen] = useState(false)

  const load = () =>
    api
      .get<{ unread: number; items: Notification[] }>('/notifications')
      .then((p) => {
        setItems(p.items)
        setUnread(p.unread)
      })
      .catch(() => undefined)

  useEffect(() => {
    if (!apiEnabled) return
    void load()
    const id = window.setInterval(() => void load(), 120_000)
    return () => window.clearInterval(id)
  }, [])

  if (!apiEnabled) return null
  const tone = (k: Notification['kind']) => (k === 'escalation' || k === 'overdue' ? 'text-destructive' : 'text-muted-foreground')

  return (
    <Popover
      open={open}
      onOpenChange={(o) => {
        setOpen(o)
        if (o) void load()
      }}
    >
      <PopoverTrigger asChild>
        <Button variant="outline" size="icon" className="relative" aria-label={t(`Notifications, ${unread} unread`, `الإشعارات، ${unread} غير مقروءة`)}>
          <Bell aria-hidden />
          {unread > 0 && (
            <span className="absolute -end-1 -top-1 min-w-4 rounded-full bg-destructive px-1 text-[10px] leading-4 font-medium text-white tabular">
              {unread > 99 ? '99+' : unread}
            </span>
          )}
        </Button>
      </PopoverTrigger>
      <PopoverContent align="end" className="w-[min(380px,90vw)] p-0">
        <div className="flex items-center justify-between border-b px-3 py-2">
          <span className="t-ui-strong">{t('Notifications', 'الإشعارات')}</span>
          {unread > 0 && (
            <Button variant="ghost" size="sm" onClick={() => void api.post('/notifications/read-all', {}).then(load)}>
              {t('Mark all read', 'تعليم الكل كمقروء')}
            </Button>
          )}
        </div>
        <ul className="max-h-[420px] overflow-y-auto">
          {items.length === 0 && <li className="px-3 py-6 text-center text-sm text-muted-foreground">{t('Nothing new.', 'لا جديد.')}</li>}
          {items.map((n) => (
            <li key={n.id} className="row-divider">
              <button
                type="button"
                className={`flex w-full flex-col items-start gap-0.5 px-3 py-2 text-start hover:bg-muted ${n.readAt ? 'opacity-70' : ''}`}
                onClick={() => {
                  if (!n.readAt) void api.post(`/notifications/${encodeURIComponent(n.id)}/read`, {}).then(load)
                  setOpen(false)
                  navigate(n.target)
                }}
              >
                <span className={`text-xs ${tone(n.kind)}`}>
                  {n.kind === 'escalation'
                    ? t('Escalation', 'تصعيد')
                    : n.kind === 'overdue'
                      ? t('Past its date', 'تجاوز موعده')
                      : n.kind === 'daily_brief'
                        ? t('Daily brief', 'ملخص اليوم')
                        : t('New in My inbox', 'جديد في صندوقي')}
                  {' · '}
                  {new Date(n.createdAt).toLocaleString('en-GB', { timeZone: 'Asia/Dubai', day: 'numeric', month: 'short', hour: '2-digit', minute: '2-digit' })}
                </span>
                <span className={`text-sm ${n.readAt ? '' : 'font-medium text-foreground'}`}>{L(n.text)}</span>
              </button>
            </li>
          ))}
        </ul>
      </PopoverContent>
    </Popover>
  )
}

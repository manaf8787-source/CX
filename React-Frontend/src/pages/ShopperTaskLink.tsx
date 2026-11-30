import { useEffect, useRef, useState } from 'react'
import { useParams } from 'react-router-dom'
import { useI18n } from '@/i18n'
import { apiEnabled } from '@/api/config'
import { checklistFromTask, cleanAnswers, msApi, type ServerTaskView } from '@/api/msAssignments'
import { DynamicForm } from '@/components/mysteryShopper/DynamicForm'
import { scoreDynamic, type Answers } from '@/utils/msDynamic'
import { BrandLogo } from '@/components/common/BrandLogo'
import { SectionCard } from '@/components/common/SectionCard'
import { InlineNote } from '@/components/common/InlineNote'
import { Button } from '@/components/ui/button'

/**
 * 30 Nov: the page a link delivery opens (WhatsApp, SMS or email link), with no sign-in. The link's code is the key: the shopper sees
 * the questions, where to go and any note from the CX team, answers save as they go, and the server scores the visit on submit. The
 * shopper never sees a score, a weight or a critical flag. An expired, used or wrong link says so.
 */
export default function ShopperTaskLink() {
  const { t, L } = useI18n()
  const { token = '' } = useParams()
  const [task, setTask] = useState<ServerTaskView | null>(null)
  const [answers, setAnswers] = useState<Answers>({})
  const [error, setError] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)
  const [done, setDone] = useState(false)

  useEffect(() => {
    if (!apiEnabled || !token) return
    msApi
      .openByLink(token)
      .then((v) => {
        setTask(v)
        setAnswers(v.answers as Answers)
      })
      .catch((e: unknown) => setError((e as Error).message))
  }, [token])

  const checklist = task ? checklistFromTask(task) : null
  const missing = checklist ? scoreDynamic(checklist, answers).missing.length : 0

  // answers save as the shopper goes, a moment after the last change (and again on submit)
  const timer = useRef<ReturnType<typeof setTimeout> | null>(null)
  function save(next: Answers) {
    setAnswers(next)
    if (timer.current) clearTimeout(timer.current)
    timer.current = setTimeout(() => {
      msApi.saveByLink(token, cleanAnswers(next)).catch(() => undefined)
    }, 800)
  }

  async function submit() {
    if (timer.current) clearTimeout(timer.current)
    setBusy(true)
    setError(null)
    try {
      await msApi.saveByLink(token, cleanAnswers(answers))
      await msApi.submitByLink(token)
      setDone(true)
    } catch (e) {
      setError((e as Error).message)
    } finally {
      setBusy(false)
    }
  }

  return (
    <main className="mx-auto flex min-h-svh max-w-2xl flex-col gap-4 bg-background p-4 text-foreground">
      <BrandLogo className="h-8 self-start" />
      {!apiEnabled && <InlineNote tone="info">{t('This page works with the portal’s server.', 'تعمل هذه الصفحة مع خادم البوابة.')}</InlineNote>}
      {error && <InlineNote tone="error">{error}</InlineNote>}
      {done ? (
        <SectionCard title={t('Thank you', 'شكراً لك')}>
          <p className="text-sm text-muted-foreground">{t('Your visit was sent to the CX team.', 'أُرسلت زيارتك إلى فريق تجربة العملاء.')}</p>
        </SectionCard>
      ) : (
        task &&
        checklist && (
          <SectionCard
            title={L(checklist.name)}
            description={
              [
                task.scenario ? L({ en: task.scenario.titleEn, ar: task.scenario.titleAr }) : null,
                task.branchName ? L(task.branchName) : null,
                task.envName ? L(task.envName) : null,
              ]
                .filter(Boolean)
                .join(' · ') || undefined
            }
          >
            <div className="flex flex-col gap-4">
              {task.returnNote && (
                <InlineNote tone="info">
                  {t('The CX team returned this visit:', 'أعاد فريق CX هذه الزيارة:')} {task.returnNote}
                </InlineNote>
              )}
              <DynamicForm checklist={checklist} answers={answers} onChange={save} showScore={false} />
              <Button className="self-end" disabled={missing > 0 || busy} onClick={() => void submit()}>
                {t('Submit', 'إرسال')}
              </Button>
            </div>
          </SectionCard>
        )
      )}
    </main>
  )
}

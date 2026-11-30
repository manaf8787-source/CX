import { useState } from 'react'
import { Plus } from 'lucide-react'
import { useI18n } from '@/i18n'
import { useAuditActor } from '@/auth/useAuditActor'
import { ENVIRONMENTS, environmentById } from '@/data/environments'
import { BRANCH_KIND_LABEL, addBranch, setBranchActive, useMsBranches, validateBranch, type MsBranchKind } from '@/data/msBranches'
import type { EnvId } from '@/types'
import { Button } from '@/components/ui/button'
import { Input } from '@/components/ui/input'
import { Switch } from '@/components/ui/switch'
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from '@/components/ui/select'
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from '@/components/ui/table'
import { SectionCard } from '@/components/common/SectionCard'
import { IN_CARD } from '@/pages/settings/SubPageHeader'

/**
 * 30 Nov (owner): the branches and galleries a visit can target, kept by the CX manager. Others see the list read-only.
 * A branch is never deleted, only switched off, so past visits keep their place.
 */
export function BranchesCard({ canEdit }: { canEdit: boolean }) {
  const { t, L } = useI18n()
  const { log } = useAuditActor()
  const branches = useMsBranches()
  const [draft, setDraft] = useState({ envId: 'dub' as EnvId, kind: 'gallery' as MsBranchKind, en: '', ar: '' })
  const [errs, setErrs] = useState<string[]>([])

  function add() {
    const name = { en: draft.en.trim(), ar: draft.ar.trim() }
    const e = validateBranch({ envId: draft.envId, name }, branches)
    setErrs(e)
    if (e.length) return
    const row = addBranch({ envId: draft.envId, kind: draft.kind, name: { en: name.en || name.ar, ar: name.ar || name.en } })
    log('action', {
      en: `Mystery shopper: branch added (${row.name.en}, ${environmentById(row.envId).name.en})`,
      ar: `التسوق السري: إضافة فرع (${row.name.ar})`,
    })
    setDraft((d) => ({ ...d, en: '', ar: '' }))
  }

  return (
    <SectionCard
      title={t('Branches and galleries', 'الفروع والمعارض')}
      description={t(
        'Where a visit can happen. Each visit records its environment, branch and product, so a critical fail reaches the right owner.',
        'أماكن الزيارات. كل زيارة تسجل البيئة والفرع والمنتج، لتصل الإخفاقات الحرجة للمالك الصحيح.',
      )}
      contentClassName={IN_CARD}
    >
      <Table>
        <TableHeader>
          <TableRow>
            <TableHead>{t('Name', 'الاسم')}</TableHead>
            <TableHead>{t('Environment', 'البيئة')}</TableHead>
            <TableHead>{t('Type', 'النوع')}</TableHead>
            <TableHead>{t('In use', 'مستخدم')}</TableHead>
          </TableRow>
        </TableHeader>
        <TableBody>
          {branches.map((br) => (
            <TableRow key={br.id}>
              <TableCell className="font-medium text-foreground">{L(br.name)}</TableCell>
              <TableCell>{L(environmentById(br.envId).name)}</TableCell>
              <TableCell>{L(BRANCH_KIND_LABEL[br.kind])}</TableCell>
              <TableCell>
                <Switch
                  checked={br.active}
                  disabled={!canEdit}
                  aria-label={t('In use', 'مستخدم')}
                  onCheckedChange={(v) => {
                    setBranchActive(br.id, v)
                    log('action', {
                      en: `Mystery shopper: branch ${v ? 'switched on' : 'switched off'} (${br.name.en})`,
                      ar: `التسوق السري: ${v ? 'تفعيل' : 'إيقاف'} فرع (${br.name.ar})`,
                    })
                  }}
                />
              </TableCell>
            </TableRow>
          ))}
        </TableBody>
      </Table>
      {canEdit && (
        <div className="flex flex-col gap-2 p-4">
          <div className="grid grid-cols-1 gap-2 md:grid-cols-[1fr_1fr_10rem_10rem_auto]">
            <Input value={draft.en} placeholder={t('Name in English', 'الاسم بالإنجليزية')} onChange={(e) => setDraft((d) => ({ ...d, en: e.target.value }))} />
            <Input
              value={draft.ar}
              dir="rtl"
              placeholder={t('Name in Arabic', 'الاسم بالعربية')}
              onChange={(e) => setDraft((d) => ({ ...d, ar: e.target.value }))}
            />
            <Select value={draft.envId} onValueChange={(v) => setDraft((d) => ({ ...d, envId: v as EnvId }))}>
              <SelectTrigger className="w-full" aria-label={t('Environment', 'البيئة')}>
                <SelectValue />
              </SelectTrigger>
              <SelectContent>
                {ENVIRONMENTS.map((e) => (
                  <SelectItem key={e.id} value={e.id}>
                    {L(e.name)}
                  </SelectItem>
                ))}
              </SelectContent>
            </Select>
            <Select value={draft.kind} onValueChange={(v) => setDraft((d) => ({ ...d, kind: v as MsBranchKind }))}>
              <SelectTrigger className="w-full" aria-label={t('Type', 'النوع')}>
                <SelectValue />
              </SelectTrigger>
              <SelectContent>
                {(Object.keys(BRANCH_KIND_LABEL) as MsBranchKind[]).map((k) => (
                  <SelectItem key={k} value={k}>
                    {L(BRANCH_KIND_LABEL[k])}
                  </SelectItem>
                ))}
              </SelectContent>
            </Select>
            <Button type="button" variant="outline" onClick={add}>
              <Plus aria-hidden />
              {t('Add', 'إضافة')}
            </Button>
          </div>
          {errs.includes('name') && <p className="text-sm text-destructive">{t('Give the branch a name.', 'أدخل اسم الفرع.')}</p>}
          {errs.includes('duplicate') && (
            <p className="text-sm text-destructive">{t('This environment already has a branch with this name.', 'يوجد فرع بنفس الاسم في هذه البيئة.')}</p>
          )}
        </div>
      )}
    </SectionCard>
  )
}

import { createContext, useContext, useMemo, useState, type ReactNode } from 'react'
import { ROLE_DEFS, roleDef } from '../data/roles'
import { useCustomRolesRevision } from '../data/customRoles'
import type { RoleDef, RoleId } from '../types'
import { apiEnabled } from '../api/config'
import { boot } from '../api/collections'

interface RoleValue {
  role: RoleDef
  setRole: (id: RoleId) => void
}

const RoleContext = createContext<RoleValue | null>(null)

const STORAGE_KEY = 'psicx.role'
const DEFAULT_ROLE: RoleId = 'cxmgr'

export function RoleProvider({ children }: { children: ReactNode }) {
  const [roleId, setRoleId] = useState<RoleId>(() => {
    // with the backend on, the role is the one on the person's account, never one kept in the browser
    if (apiEnabled && boot.me) return boot.me.roleId
    try {
      const saved = localStorage.getItem(STORAGE_KEY) as RoleId | null
      if (saved && ROLE_DEFS.some((r) => r.id === saved)) return saved
    } catch {
      /* ignore */
    }
    return DEFAULT_ROLE
  })

  const customRev = useCustomRolesRevision()
  const value = useMemo<RoleValue>(
    () => ({
      role: roleDef(roleId) ?? roleDef(DEFAULT_ROLE)!,
      setRole: (id: RoleId) => {
        setRoleId(id)
        try {
          localStorage.setItem(STORAGE_KEY, id)
        } catch {
          /* ignore */
        }
      },
    }),
    // oxlint-disable-next-line react-hooks/exhaustive-deps
    [roleId, customRev],
  )

  return <RoleContext.Provider value={value}>{children}</RoleContext.Provider>
}

export function useRole(): RoleValue {
  const ctx = useContext(RoleContext)
  if (!ctx) throw new Error('useRole must be used inside RoleProvider')
  return ctx
}

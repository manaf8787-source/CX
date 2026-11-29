import { beforeAll, beforeEach, describe, expect, it } from 'vitest'
import type { ReactNode } from 'react'
import { screen, waitFor } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { preferReducedMotion, renderWithProviders } from '@/test/render'
import { RequireAuth } from '@/auth/AuthContext'
import { readSession } from '@/auth/session'
import Login from './Login'

// 19 Nov (owner): nobody picks a role at sign-in. A person signs in with the work email the super admin invited; the role comes from the
// account. In the prototype the password is not stored or checked; the sample accounts fill the form for the demo.

beforeAll(() => preferReducedMotion())
beforeEach(() => localStorage.clear())

const Protected = () => (
  <RequireAuth>
    <p>Protected page</p>
  </RequireAuth>
)

const open = (extra: { path: string; element: ReactNode }[] = [], lang: 'en' | 'ar' = 'en') =>
  renderWithProviders(<Login />, { route: '/login', path: '/login', routes: extra, lang })

async function signInAs(email: string) {
  await userEvent.type(screen.getByLabelText('Work email'), email)
  await userEvent.type(screen.getByLabelText('Password'), 'anything')
  await userEvent.click(screen.getByRole('button', { name: 'Sign in' }))
}

describe('sign-in with the invited email', () => {
  it('asks for the work email and a password, says the role is on the account, and that there is no self sign-up', () => {
    open()
    expect(screen.getByRole('heading', { level: 1, name: 'Sign in' })).toBeInTheDocument()
    expect(screen.getByText('Use the work email the super admin invited. Your role is set on your account.')).toBeInTheDocument()
    expect(screen.getByLabelText('Work email')).toHaveAttribute('type', 'email')
    expect(screen.getByLabelText('Password')).toHaveAttribute('type', 'password')
    expect(screen.getByText(/Prototype: the password is not stored or checked yet/)).toBeInTheDocument()
    expect(screen.getByText(/there is no self sign-up/)).toBeInTheDocument()
    // no role picker any more
    expect(screen.queryAllByRole('radio').filter((r) => r.closest('form'))).toHaveLength(0)
  })

  it('needs an email and a password before it looks anyone up', async () => {
    open()
    await userEvent.click(screen.getByRole('button', { name: 'Sign in' }))
    expect(await screen.findByText('Enter your work email.')).toBeInTheDocument()
    expect(screen.getByText('Enter your password.')).toBeInTheDocument()
    expect(readSession()).toBeNull()
  })

  it('refuses an email that has no account, and one whose invitation was not accepted yet', async () => {
    open()
    await signInAs('nobody@psi.sample')
    expect(await screen.findByText('No account with this email. Ask the super admin for an invitation.')).toBeInTheDocument()
    expect(readSession()).toBeNull()
    await userEvent.clear(screen.getByLabelText('Work email'))
    await userEvent.type(screen.getByLabelText('Work email'), 'aftersales.lead@psi.sample')
    await userEvent.click(screen.getByRole('button', { name: 'Sign in' }))
    expect(await screen.findByText('Your invitation has not been accepted yet. Open the invitation link you received.')).toBeInTheDocument()
    expect(readSession()).toBeNull()
  })

  it('a sample account fills the form; signing in lands on the role’s own home (the CX manager on Home)', async () => {
    open([{ path: '/home', element: <p>Home page</p> }])
    await userEvent.click(screen.getByText('Sample accounts for the demo'))
    await userEvent.click(screen.getByRole('button', { name: /cx\.manager@psi\.sample/ }))
    expect(screen.getByLabelText('Work email')).toHaveValue('cx.manager@psi.sample')
    await userEvent.click(screen.getByRole('button', { name: 'Sign in' }))
    await waitFor(() => expect(screen.getByTestId('location')).toHaveTextContent('/home'), { timeout: 4000 })
    expect(readSession()?.email).toBe('cx.manager@psi.sample')
    expect(localStorage.getItem('psicx.role')).toBe('cxmgr')
  })

  it('the Internal Audit and Marketing Lead lands on the overview (F35)', async () => {
    open([{ path: '/overview', element: <p>Overview page</p> }])
    await signInAs('audit@psi.sample')
    await waitFor(() => expect(screen.getByTestId('location')).toHaveTextContent('/overview'), { timeout: 4000 })
  })

  it('sends a signed-out visitor to /login and back to the page they wanted', async () => {
    renderWithProviders(<Protected />, { route: '/actions/signals', path: '/actions/signals', routes: [{ path: '/login', element: <Login /> }] })
    expect(screen.getByTestId('location')).toHaveTextContent('/login')
    await signInAs('cx.manager@psi.sample')
    expect(await screen.findByText('Protected page', {}, { timeout: 4000 })).toBeInTheDocument()
    expect(screen.getByTestId('location')).toHaveTextContent('/actions/signals')
  })

  it('renders in Arabic', () => {
    open([], 'ar')
    expect(document.documentElement.dir).toBe('rtl')
    expect(screen.getByRole('heading', { level: 1, name: 'تسجيل الدخول' })).toBeInTheDocument()
    expect(screen.getByRole('button', { name: 'تسجيل الدخول' })).toBeInTheDocument()
    expect(screen.getByLabelText('البريد الوظيفي')).toBeInTheDocument()
    expect(screen.getByText('حسابات نموذجية للعرض')).toBeInTheDocument()
  })
})

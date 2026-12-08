/*
 *The MIT License (MIT)
 * Copyright (c) 2025 NewMedia Centre - Delft University of Technology
 *
 * Permission is hereby granted, free of charge, to any person obtaining a copy of this software
 * and associated documentation files (the "Software"), to deal in the Software without restriction,
 * including without limitation the rights to use, copy, modify, merge, publish, distribute, sublicense,
 * and/or sell copies of the Software, and to permit persons to whom the Software is furnished to do so,
 * subject to the following conditions:
 *
 * The above copyright notice and this permission notice shall be included in all copies or substantial
 * portions of the Software.
 *
 * THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED
 * TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL
 * THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT,
 * TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.
 */

// import dependencies
import { serializeCookie } from 'oslo/cookie'
import { lucia, logger } from '@/server/db/auth'
import { prisma } from '@/server/db'
import { env } from '@/server/environment'
import { currentDevLoginBlocker, devUserId, withDevAdmin } from '@/server/db/dev-login'

// import types
import type { Request, Response } from 'express'

const form = `<!DOCTYPE html>
<html lang="en"><head><meta charset="utf-8"><title>HANDZONe development login</title></head>
<body style="font-family: sans-serif; max-width: 28rem; margin: 3rem auto">
<h1>Development login</h1>
<p>For development with <b>simulated robots only</b>. Anyone on this network can log in here under any name.</p>
<form method="get" action="/api/auth/dev">
<p><label>Name<br><input name="name" required maxlength="40" autofocus></label></p>
<p><label><input type="checkbox" name="admin"> Teacher (admin): can approve session requests</label></p>
<p><button type="submit">Log in</button></p>
</form>
</body></html>`

/** GET /api/auth/dev: the login form, or with ?name= the login itself */
export const devLogin = async (req: Request, res: Response) => {
	if (!env.DEV_LOGIN) {
		return res.status(404).send()
	}
	const blocker = currentDevLoginBlocker(req.ip)
	if (blocker) {
		logger.warn('Development login refused', { reason: blocker, address: req.ip })
		return res.status(403).type('text/plain').send(`Development login refused: ${blocker}`)
	}

	const name = req.query.name?.toString().trim() ?? ''
	if (!name) {
		return res.status(200).type('html').send(form)
	}
	const id = devUserId(name)
	if (!id || name.length > 40) {
		return res.status(400).type('text/plain').send('Use a name of 1 to 40 characters with letters or digits.')
	}
	// with a physical robot connected only the configured names are teachers
	const admin = withDevAdmin({ id, admin: req.query.admin === 'on' }).admin

	const user = await prisma.user.upsert({
		where: { id },
		update: { name, admin },
		create: { id, name, admin },
	})
	const session = await lucia.createSession(user.id, {})
	const sessionCookie = lucia.createSessionCookie(session.id)
	res.appendHeader('Set-Cookie', serializeCookie(sessionCookie.name, sessionCookie.value, sessionCookie.attributes))
	logger.warn(env.DEV_LOGIN_PHYSICAL ? 'Development login (DEV_LOGIN_PHYSICAL is on)' : 'Development login',
		{ user: user.id, admin, address: req.ip })

	return res.status(302).redirect('/')
}

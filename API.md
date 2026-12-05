# skodsborg.try.be: reverse-engineered API notes

The platform is Trybe (try.be), a Laravel backend with React islands mounted on server-rendered Blade pages. Sources: `take1.har` (2026-11-27), live read-only probing, and the public JS bundle (`/build/assets/app-*.js`). The CLI in `src/Skod` implements everything marked ✅.

## Constants
- Base: `https://skodsborg.try.be`, served behind Cloudflare (sets `__cf_bm`). A plain non-browser User-Agent works fine.
- `site_id`: `a1ecf099-7de7-4b0f-80e4-022d3e414f5f`
- `brand_id` (login form): `a1ecf099-7455-4460-9ab3-cdd5fedd3825`
- `organisation_id`: `a1ecf090-9bc7-4b55-bc01-b5dc99af9658`
- Timezone: Europe/Copenhagen. The API returns times with offsets, e.g. `2026-12-01T07:00:00+01:00`.
- IDs are 24-hex Mongo ObjectIds. The CLI shows the last 6 chars as a short id.
- JSON endpoints want `Accept: application/json`. Without it Laravel may return HTML or redirects.
- Page language follows `Accept-Language`: `en-GB` gives "1 December 2026", `en-US` gives "December 1, 2026".

## Auth ✅
1. `GET /login`. This sets the `production-shop-api_session` cookie plus a second, random-named, encrypted cookie. Both are httponly and last 2h. The page has `<input name="_token">` (CSRF) and `<input name="brand_id">`.
2. `POST /login` (form-urlencoded) with `_token`, `brand_id`, `email` and `password`.
   - Success: `302 → /home`.
   - Failure: presumably `302 → /login` with flashed errors. This is untested; the CLI treats it as a failure.
- Session check: `GET /my-account/me` returns `200 {data:{id, first_name, last_name, full_name, email, phone, labels}}`, or `401` when logged out.
- `GET /logout` logs out.
- The CLI caches cookies in `%LOCALAPPDATA%\skod\cookies.json` and logs in again when `/me` returns 401.

## Schedule ✅
`GET /api/schedule?site_id=…&date_from=2026-11-27T00:00:00+01:00&date_to=2026-12-03`
- **Requires login.** Anonymous requests get `200` with `data: []`.
- Returns `data[]` sessions: `{id, start_time, end_time, capacity, remaining_capacity, waitlist_enabled, price, practitioner{id,name,gender}, session_type{id, name, description(html), image}}`.
- Also returns `categories[]` ("Hold", "Skodsborg Reformer Studio", "SpaDay", "Treatments") and `practitioners[]`.
- The site requests one week at a time. The CLI does the same and filters by local date.
- `session.id` is the **session_id**. `session_type.id` is the **offering_id**.

## Booking ✅ (implemented; not yet run by the CLI end-to-end)
1. `GET /basket` returns the current basket. An empty one has `id: null, items: []`.
2. `POST /basket/add-item` (JSON):
   ```json
   {"offering_id":"<session_type.id>","offering_type":"session",
    "guests":[{"name":"First Last","is_lead_booker":true,"first_name":"First","last_name":"Last"}],
    "item_configuration":{"session_id":"<session.id>"}}
   ```
   - Returns `201 {data: basket}`, and `items[]` has `will_be_waitlisted` (true if the class is full) and `validity{valid, errors[]}`.
   - The reservation holds for about 15 min (`reserved_until`).
   - No CSRF header or token was sent by the browser for this endpoint.
3. `GET /checkout` is HTML with `window.basketId`. The browser loads it before paying, and the CLI does the same.
4. `POST /checkout/payment` (form-urlencoded) with `special_requests=`. It returns `302 → /checkout/success`. No `_token` was sent.
5. `GET /checkout/success` embeds `window.order = {id, order_ref, status:"submitted", items[...]}`.
- Free classes (price 0) need no payment step. Paid offerings go through Adyen, which the CLI does not support.
- The site doesn't stop you booking a class you already hold. The CLI refuses unless you pass `--force`.

## Orders ✅
- `GET /my-account/orders` (upcoming) and `?previous=true` (previous) are HTML pages that list order cards. Each card links to `/my-account/orders/{orderId}` and has a ref like `ACA6BC`. The lists are paginated with Laravel's paginator at 5 orders a page: `nav[aria-label="Pagination Navigation"]` holds an absolute `a[rel=next]` link to `?page=2` (or `?previous=true&page=2`), and the last page has no `rel=next`. The client follows `rel=next` (seen 2026-12-05).
- "Upcoming" orders can contain items that are already in the past. The CLI filters those out.
- `GET /my-account/orders/{orderId}` is HTML.
  - The order ref is in `nav[aria-label=Breadcrumb] [aria-current=page]`.
  - Each item is an `<li>` containing:
    - `div[data-props]`, the reschedule React component. Its JSON has `orderId, itemId, token, offeringId, offeringType, offeringName, siteId, currentTime, duration, currentPrice, numberOfGuests, canReschedule`.
    - `div.react-cancel-order-item-button` with `data-can`, `data-message`, `data-cancelled`, `data-order-id`, `data-item-id` and `data-token` (the session CSRF token).
    - A status pill `<span>` next to the offering name, e.g. "Waitlist". Booked items have no pill.

## Cancel ✅ (implemented; not yet run end-to-end)
`POST /my-account/orders/{orderId}/items/{itemId}/cancel` with JSON `{"token":"<data-token>"}`. Any status above 299 means it failed. This comes from the JS bundle.

## Reschedule (in JS, not implemented)
- `POST …/items/{itemId}/reschedule/quote` takes `{time, token}`.
- `POST …/items/{itemId}/reschedule` takes `{time, accept_forfeit, token, pricing_acceptance_token}`.
- `POST …/items/{itemId}/reschedule/accept` takes `{time, token, pricing_acceptance_token}`.
- Classes seen so far all have `canReschedule: false`.

## Other pages
`/my-account` (profile form), `/my-account/membership`, `/my-account/credits`, `/home`, `/schedule` (the React app shell).

## Open questions
- What a waitlisted booking looks like when it gets promoted (email only, or does the status pill change?).
- When booking opens, i.e. how many days ahead sessions appear.
- Login failure behaviour and rate limiting.

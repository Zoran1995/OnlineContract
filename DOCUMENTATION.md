# 👶 KidzStyle – Technical Documentation

> Complete API Reference, Database Schema, and Developer Guide for the Children's Clothing E-commerce Platform

---

## Table of Contents
1. [Project Overview](#project-overview)
2. [Technology Stack](#technology-stack)
3. [UI/UX Design System](#uiux-design-system)
4. [Database Schema](#database-schema)
5. [API Endpoints](#api-endpoints)
6. [Frontend Pages](#frontend-pages)
7. [Services](#services)
8. [Authentication & Authorization](#authentication--authorization)
9. [Key Features](#key-features)
10. [Data Transfer Objects (DTOs)](#data-transfer-objects-dtos)
11. [Helper Classes](#helper-classes)
12. [Testing](#testing)
13. [Configuration](#configuration)
14. [Deployment Notes](#deployment-notes)

---

## Project Overview

**KidzStyle** is a full-stack e-commerce platform specialized in children's clothing, built with ASP.NET Core and a modern pastel-themed frontend. The platform serves as an online store for parents to browse and purchase quality children's apparel with features like size/color variants, multiple store locations, and secure online payments.

### Key Capabilities
- **🛒 Online Store**: Browse adorable children's clothing with advanced filtering by size, color, and price
- **👗 Product Catalog**: Products with variants (size, color), professional photos, inventory tracking
- **🛍️ Shopping Cart**: Both authenticated and anonymous cart functionality with seamless session bridging
- **💳 Payment Processing**: Integration with WSPay payment gateway + Cash on Delivery option
- **👨‍👩‍👧 User Management**: Multi-role system with customers, workers, managers, and administrators
- **📦 Order Management**: Track orders through various states (Draft → Submitted → Accepted → Delivered)
- **⭐ Customer Reviews**: Star ratings and testimonials to build trust
- **📊 Reporting**: End-of-Month (EOM) reports with PDF generation
- **🏪 Multi-Store**: Multiple store locations with inventory per store

---

## Technology Stack

### Backend
| Component | Technology |
|-----------|------------|
| Framework | ASP.NET Core (.NET 9.0) |
| Database | Microsoft SQL Server |
| ORM | Entity Framework Core 9.0 |
| Authentication | Cookie-based Authentication |
| Email | MailKit 4.1.0 (SMTP via Gmail) |
| PDF Generation | QuestPDF 2024.10.2 |
| Testing | SQLite (In-Memory) |

### Frontend
| Component | Technology |
|-----------|------------|
| UI Framework | Vanilla HTML/CSS/JavaScript |
| CSS Framework | TailwindCSS + DaisyUI (via CDN) |
| Theme | Custom Pastel Theme (child-friendly design) |
| Font | Poppins (Google Fonts) |
| Icons | Material Icons (Google) |
| Build Tools | PostCSS, TailwindCSS config |

### Design Philosophy
- **Child-Friendly**: Soft pastel colors that appeal to parents shopping for children
- **Modern & Clean**: Glassmorphism effects, smooth animations, rounded corners
- **Trust-Building**: Customer reviews, star ratings, quality guarantees
- **Responsive**: Mobile-first design for shopping on any device

---

## UI/UX Design System

### Color Palette

| Color | CSS Variable | Hex Value | Usage |
|-------|--------------|-----------|-------|
| Brand Primary | `--brand-500` | `#7a62ff` | Buttons, links, accents |
| Brand Light | `--brand-100` | `#ebe6ff` | Hover states, backgrounds |
| Brand Dark | `--brand-700` | `#5c48cc` | Active states |
| Pastel Pink | `--pastel-pink` | `#ffdee9` | Gradients, cards |
| Pastel Blue | `--pastel-blue` | `#bde4ff` | Gradients, highlights |
| Pastel Yellow | `--pastel-yellow` | `#fff9c4` | Accents |
| Pastel Lavender | `--pastel-lavender` | `#e8dff5` | Backgrounds |
| Pastel Mint | `--pastel-mint` | `#c8f7dc` | Success states |
| Surface | `--surface` | `#ffffff` | Cards, modals |
| Text Primary | `--text-primary` | `#1f2937` | Main text |
| Text Muted | `--text-muted` | `#6b7280` | Secondary text |

### Typography

```css
/* Primary Font */
font-family: 'Poppins', sans-serif;

/* Headings */
h1: 2.5rem (40px), font-weight: 700
h2: 2rem (32px), font-weight: 600
h3: 1.5rem (24px), font-weight: 600

/* Body Text */
body: 1rem (16px), font-weight: 400
small: 0.875rem (14px), font-weight: 400
```

### Component Styles

#### Buttons
```css
/* Primary Button */
.btn-primary {
  background: linear-gradient(135deg, var(--brand-500), #9f7aea);
  color: white;
  border-radius: 0.5rem;
  padding: 0.75rem 1.5rem;
  transition: all 0.3s ease;
}

/* Ghost/Outline Button */
.btn-outline {
  border: 2px solid var(--brand-500);
  color: var(--brand-500);
  background: transparent;
}
```

#### Cards
```css
/* Product Card */
.card {
  background: white;
  border-radius: 1rem;
  box-shadow: 0 4px 15px rgba(0, 0, 0, 0.08);
  transition: transform 0.3s, box-shadow 0.3s;
}

.card:hover {
  transform: translateY(-5px);
  box-shadow: 0 8px 25px rgba(0, 0, 0, 0.12);
}
```

#### Glassmorphism Effects
```css
/* Glass Panel */
.glass {
  background: rgba(255, 255, 255, 0.85);
  backdrop-filter: blur(10px);
  border: 1px solid rgba(255, 255, 255, 0.5);
}
```

### Animation Guidelines

| Animation | Duration | Easing | Usage |
|-----------|----------|--------|-------|
| Hover transitions | 0.3s | ease | Buttons, cards |
| Fade in | 0.5s | ease-out | Page elements |
| Slide up | 0.6s | cubic-bezier | Hero content |
| Scale | 0.3s | ease | Icons, avatars |

### Page Layout Structure

```
┌─────────────────────────────────────────────────────────────┐
│                         Navbar                               │
│  [Logo] [Home] [Collections] [About] [Contact]    [Cart] 🛒  │
├─────────────────────────────────────────────────────────────┤
│                                                              │
│                      Hero Section                            │
│           "Adorable Clothes for Your Little Ones"            │
│                    [Shop Now Button]                         │
│                                                              │
├─────────────────────────────────────────────────────────────┤
│                                                              │
│                   Featured Products                          │
│    ┌─────┐  ┌─────┐  ┌─────┐  ┌─────┐                       │
│    │Card │  │Card │  │Card │  │Card │                       │
│    └─────┘  └─────┘  └─────┘  └─────┘                       │
│                                                              │
├─────────────────────────────────────────────────────────────┤
│                                                              │
│                   Customer Reviews                           │
│                  ⭐⭐⭐⭐⭐ (4.8/5)                          │
│                 "Great quality clothes!"                     │
│                                                              │
├─────────────────────────────────────────────────────────────┤
│                         Footer                               │
│       [About] [Terms] [Privacy] [Contact]                   │
│              © 2026 KidzStyle                                │
└─────────────────────────────────────────────────────────────┘
```

### Responsive Breakpoints

| Breakpoint | Width | Usage |
|------------|-------|-------|
| Mobile | < 640px | Single column, stacked nav |
| Tablet | 640px - 1024px | 2-column grid |
| Desktop | > 1024px | Full layout, 4-column grid |

### Accessibility Guidelines

- **Color Contrast**: All text meets WCAG AA standards (4.5:1 ratio)
- **Focus States**: Visible focus rings on interactive elements
- **Alt Text**: All product images have descriptive alt text
- **Keyboard Navigation**: Full keyboard accessibility
- **Screen Readers**: Proper ARIA labels and semantic HTML

### Infrastructure
| Component | Technology |
|-----------|------------|
| Session Storage | Distributed Memory Cache (Redis-ready) |
| Data Protection | ASP.NET Core Data Protection (file-based keys) |
| Background Jobs | IHostedService (EOM Report, Draft Purge) |

---

## Database Schema

### Core Tables

#### Users & Authentication
| Table | Description |
|-------|-------------|
| `ax_user` | Users (customers, workers, managers, admins) and groups/teams |
| `password_reset_token` | Password reset tokens with expiry |

**ax_user columns:**
- `ax_user_id`, `first_name`, `last_name`, `code` (username), `password` (hashed)
- `email`, `phone_number`, `city`, `street_address`, `postal_code`
- `role_id` (5=Customer, 6=Worker, 7=Manager, 8=Administrator)
- `is_group` (true for teams), `owner_id` (team membership)
- `is_active`, `is_deleted`, `is_temp_password`, `stamp`

#### Products & Inventory
| Table | Description |
|-------|-------------|
| `product` | Base product information |
| `product_variant` | Product variants (size, color, price, photo) |
| `product_inventory` | Inventory quantities per variant per store |
| `store` | Store locations |

**product_variant columns:**
- `product_variant_id`, `product_id`, `size`, `color`, `amount` (price)
- `photo_file_name`, `is_active`, `is_deleted`, `stamp`

#### Contracts & Orders
| Table | Description |
|-------|-------------|
| `contract` | Order header (customer, state, amounts) |
| `contract_det` | Order line items (variant, quantity, price) |
| `contract_state` | State machine configuration |
| `contract_state_transition` | Valid state transitions |

**contract columns:**
- `contract_id`, `input_user_id` (customer), `contract_state`
- `amount`, `amt_matched` (paid amount)
- `delivered_dt`, `written_off_dt`, `rejected_dt`, `cancelled_dt`
- `stamp`, `is_active`, `is_deleted`

**Contract States:** Draft(9) → Submitted(10) → Accepted(11) → PartiallyAccepted(12) → Rejected(13) → InProgress(14) → Completed(15) → Dispatched(16) → Delivered(17) → Returned(18) → Cancelled(19) → WrittenOff(20) → Refunded(21)

#### Payments
| Table | Description |
|-------|-------------|
| `payment` | Payment records linked to contracts |

**payment columns:**
- `payment_id`, `contract_id`, `provider` (WSPay)
- `external_order_id`, `amt_gross`, `currency`, `status`
- `transaction_id`, `last_callback_dt`, `last_callback_status`

#### Tasks & Approvals
| Table | Description |
|-------|-------------|
| `task` | Workflow tasks (approval, reminders) |
| `approval_rule` | Business rules for write-offs, refunds |

**task columns:**
- `task_id`, `subject`, `comments`, `priority`, `status`
- `assigned_to_user_id`, `initiated_by_user_id`, `contract_id`
- `reminder_dt`, `completed_dt`, `stamp`

#### Supporting Tables
| Table | Description |
|-------|-------------|
| `lookup_set` | Lookup values (states, priorities, etc.) |
| `note` | Notes attached to contracts or products |
| `event_log` | System event logging (info, warning, error) |
| `scheduler_process` | Background job tracking |

### Key Functions & Stored Procedures
- `dbo.GetLocalTime()` - Returns server local time (Central European)
- `dbo.fn_get_lookup_value(@id)` - Get lookup value by ID
- `dbo.ufn_contract_next_state_names(@state)` - Valid next states for a contract
- `dbo.ufn_item_next_state_names(@state)` - Valid next states for contract items
- `dbo.usp_DeleteDraftContractsBatch` - Batch delete expired draft contracts (one transaction per contract; a contract
  that cannot be deleted is logged to `event_log` and counted as failed). Like every module it must be created with
  `QUOTED_IDENTIFIER` and `ANSI_NULLS` ON (filtered indexes on `dbo.contract`); `schema.sql` sets both explicitly.
  It runs with `XACT_ABORT ON`, so a cancelled or timed-out call (e.g. application shutdown) rolls back only the
  contract in progress instead of leaving its transaction open on the connection.
  Its child deletes rely on the `contract_id` indexes of `task`, `note` (`IX_note_contract`), `contract_det` and `payment`.

---

## API Endpoints

### Authentication (`/api/auth`, `/api`)
| Method | Endpoint | Description | Auth |
|--------|----------|-------------|------|
| POST | `/api/login` | User login | No |
| POST | `/api/auth/login` | User login (alias) | No |
| POST | `/api/logout` | User logout | Yes |
| POST | `/api/auth/logout` | User logout (alias) | Yes |
| POST | `/api/auth/forgot-password` | Request password reset | No |
| GET | `/api/auth/reset-token/{token}` | Validate reset token | No |
| POST | `/api/auth/reset-password` | Complete password reset | No |
| POST | `/api/register` | User registration (always Customer; another role only when called by a signed-in Manager/Admin, and only Admin may assign Administrator) | No |

### Users (`/api/users`)
Manager or Administrator only (403 for other roles). Managers cannot assign the Administrator role or change Administrator accounts. The audit user is taken from the signed-in session (a `userId` query value is ignored).

| Method | Endpoint | Description | Auth |
|--------|----------|-------------|------|
| GET | `/api/users` | List users (paginated, filterable) | Manager/Admin |
| POST | `/api/users` | Create user | Manager/Admin |
| PUT | `/api/users/{id}` | Update user | Manager/Admin |
| POST | `/api/users/{id}/activate` | Activate user | Manager/Admin |
| POST | `/api/users/{id}/deactivate` | Deactivate user | Manager/Admin |
| POST | `/api/users/{id}/delete` | Delete user (soft) | Manager/Admin |
| POST | `/api/users/change-temp-password` | Change temporary password | No |

### Groups/Teams (`/api/groups`)
| Method | Endpoint | Description | Auth |
|--------|----------|-------------|------|
| GET | `/api/groups` | List active groups (for dropdowns) | Yes |

### Profile (`/api/profile`)
| Method | Endpoint | Description | Auth |
|--------|----------|-------------|------|
| GET | `/api/profile` | Get current user profile | Yes |
| PUT | `/api/profile` | Update current user profile | Yes |

### Contracts (`/api/contracts`)
| Method | Endpoint | Description | Auth |
|--------|----------|-------------|------|
| GET | `/api/contracts` | List contracts (paginated): staff (Worker, Manager, Administrator) see every contract, everyone else only their own. Filters: `contractId` (exact contract ID; anything but a positive whole number returns 400), `state` (a state name such as `WrittenOff`, its label such as "Written Off" in any capitalization, or its lookup ID; anything else returns 400), `name`, `fromDate`, `toDate` (a date that cannot be read returns 400); every populated filter must match (a contract ID does not bypass the others). `sortBy` (+ `sortDir`): `id`, `allocationStatus` (not fully allocated first), `customerFullName`, `amount`, `contractState` (workflow order, the lookup ID, like the status columns of the other grids), `entryDate`, `deliveredDate`, `writtenOffDate`, `rejectedDate`, `cancelledDate`, `refundedDate`; sorted in the database before paging, ties by contract ID, contracts without the date (1900-01-01) last | Yes |
| GET | `/api/contracts/{id}` | Get contract details | Yes |
| GET | `/api/contracts/{id}/items` | Get contract line items | Yes |
| PUT | `/api/contracts/{id}/items/{detId}` | Update contract item | Yes |
| DELETE | `/api/contracts/{id}/items/{detId}` | Delete contract item | Yes |
| POST | `/api/contracts/{id}/submit` | Submit contract (COD) | Yes |
| POST | `/api/contracts/{id}/submit-payment` | Submit with online payment | Yes |
| POST | `/api/contracts/{id}/cancel` | Cancel contract | Yes |
| POST | `/api/contracts/{id}/state` | Change contract state | Yes |
| GET | `/api/contracts/export` | Export contracts to CSV: the contracts the grid lists for the same user and filters (incl. `contractId`, state labels such as "Written Off", no deleted or inactive contracts; invalid filters return 400 like the grid) | Yes |

### Contract Items Workflow (`/api/contracts/items`)
| Method | Endpoint | Description | Auth |
|--------|----------|-------------|------|
| GET | `/api/contracts/items/{id}/state/modal-data` | Get state change modal data | Contract owner or staff |
| POST | `/api/contracts/items/{id}/state/set` | Set item state | Staff (Worker/Manager/Admin) |

### Contract Notes (`/api/contracts/{id}/notes`)
| Method | Endpoint | Description | Auth |
|--------|----------|-------------|------|
| GET | `/api/contracts/{id}/notes` | List notes for contract | Contract owner or staff |
| PUT | `/api/contracts/{id}/notes` | Add/update/delete notes (bulk) | Contract owner or staff |

### Products (`/api/products`)
| Method | Endpoint | Description | Auth |
|--------|----------|-------------|------|
| GET | `/api/products` | List products (admin grid) | Yes |
| GET | `/api/products/cards` | Get product cards (public) | No |
| GET | `/api/products/filter-options` | Get filter options (sizes, colors, price range) | No |
| GET | `/api/products/{id}` | Get product details | Yes |
| POST | `/api/products` | Create product | Yes |
| PUT | `/api/products/{id}` | Update product | Yes |
| POST | `/api/products/{id}/activate` | Activate product | Yes |
| POST | `/api/products/{id}/deactivate` | Deactivate product | Yes |
| DELETE | `/api/products/{id}` | Delete product | Yes |

### Product Variants (`/api/product-variants`, `/api/variants`)
| Method | Endpoint | Description | Auth |
|--------|----------|-------------|------|
| GET | `/api/products/{id}/variants` | Get distinct sizes/colors | No |
| GET | `/api/variants/by-selection` | Get variant by size/color | No |
| GET | `/api/variants/{id}/availability` | Get inventory availability | No |
| POST | `/api/product-variants/{id}/activate` | Activate variant | Yes |
| POST | `/api/product-variants/{id}/deactivate` | Deactivate variant | Yes |

### Product Notes (`/api/products/{id}/notes`)
| Method | Endpoint | Description | Auth |
|--------|----------|-------------|------|
| GET | `/api/products/{id}/notes` | List notes for product | Yes |
| POST | `/api/products/{id}/notes` | Add note to product | Yes |

### Cart (`/api/cart`)
| Method | Endpoint | Description | Auth |
|--------|----------|-------------|------|
| POST | `/api/cart/items` | Add item to cart | Yes |
| POST | `/api/cart/merge-anon` | Merge anonymous cart after login | Yes |

### Anonymous Cart (`/api/anon-cart`)
| Method | Endpoint | Description | Auth |
|--------|----------|-------------|------|
| POST | `/api/anon-cart/items` | Add item to anonymous cart | No |
| GET | `/api/anon-cart/summary` | Get anonymous cart summary | No |
| DELETE | `/api/anon-cart` | Clear anonymous cart | No |

### Session (`/api/session`)
| Method | Endpoint | Description | Auth |
|--------|----------|-------------|------|
| POST | `/api/session/pending-add` | Set pending add-to-cart | No |
| GET | `/api/session/pending-add` | Get pending add-to-cart | No |
| DELETE | `/api/session/pending-add` | Clear pending add-to-cart | No |

### Stores (`/api/stores`)
| Method | Endpoint | Description | Auth |
|--------|----------|-------------|------|
| GET | `/api/stores` | List all stores | No |
| PUT | `/api/stores/{id}` | Update store details | Manager/Admin |

### Payments (`/api/payments`)
| Method | Endpoint | Description | Auth |
|--------|----------|-------------|------|
| GET | `/api/payments/status` | Get payment status | No |
| POST | `/api/payments/webhook` | Legacy generic payment webhook (marks contract paid) | HMAC signature |
| POST | `/api/payments/wspay/callback` | WSPay callback (success/failure) | No |
| POST | `/api/payments/wspay/mock-callback` | Mock callback (testing only) | No |

`/api/payments/webhook` requires `contractId`, `status`, `timestamp` (Unix seconds, at most 5 minutes from server time) and
`signature` = hex (or Base64) HMAC-SHA256 of `"{contractId}|{status}|{timestamp}"` with `Payments:WSPay:WebhookSecret`.
Without a configured secret the endpoint returns 503; an invalid signature or stale timestamp returns 401.

Online submit keeps one payable request per contract: retrying with the same amount returns the existing pending
reference; if the amount changed, the old pending request is marked `Cancelled` and a success callback for it is rejected
(logged as a warning so staff can refund it).

### Tasks (`/api/tasks`)
| Method | Endpoint | Description | Auth |
|--------|----------|-------------|------|
| GET | `/api/tasks` | List tasks (paginated, filterable) | Yes |
| GET | `/api/tasks/{id}` | Get task details | Yes |
| GET | `/api/tasks/lookups` | Get priority/status lookups | Yes |
| GET | `/api/tasks/contract-pending` | Check pending tasks for contract | Contract owner or staff |
| PUT | `/api/tasks/{id}` | Update priority/comments (admin, assignee or its owner, initiator - same as status change). The comments of an approval request (Refund Approval / Write-Off; `isApprovalTask` in `GET /api/tasks/{id}`) cannot be changed - they carry the requested amount | Yes |
| POST | `/api/tasks/{id}/status` | Set task status. Only the team an approval request is assigned to (or an administrator) can approve or reject it (`403` otherwise; the requester can still cancel it). Approving a refund task processes the refund; if it fails (no completed payment, unreadable amount, refund rejected) the whole change is rolled back and `400 { success:false, message }` is returned | Yes |

### Notes (`/api/notes`)
Staff only (Worker/Manager/Admin); other users get 403.

| Method | Endpoint | Description | Auth |
|--------|----------|-------------|------|
| GET | `/api/notes` | List all notes | Yes |
| GET | `/api/notes/{id}` | Get note details | Yes |
| POST | `/api/notes` | Create note | Yes |
| PUT | `/api/notes/{id}` | Update note | Yes |
| DELETE | `/api/notes/{id}` | Delete note | Yes |
| POST | `/api/notes/{id}/activate` | Activate note | Yes |
| POST | `/api/notes/{id}/deactivate` | Deactivate note | Yes |

### Approval Rules (`/api/approval-rules`)
Managers and Administrators only; other users get 403 (the menu hides the page from them too).

| Method | Endpoint | Description | Auth |
|--------|----------|-------------|------|
| GET | `/api/approval-rules` | List approval rules | Yes |
| GET | `/api/approval-rules/{id}` | Get rule details | Yes |
| PUT | `/api/approval-rules/{id}` | Update rule | Yes |
| POST | `/api/approval-rules/{id}/activate` | Activate rule | Yes |
| POST | `/api/approval-rules/{id}/deactivate` | Deactivate rule | Yes |

### Event Log (`/api/event-log`)
| Method | Endpoint | Description | Auth |
|--------|----------|-------------|------|
| GET | `/api/event-log` | List events (paginated, filterable) | Manager/Admin |
| GET | `/api/event-log/export` | Export events to CSV (same filters as the grid, incl. `userId`) | Manager/Admin |

### Reports (`/api/reports`)
| Method | Endpoint | Description | Auth |
|--------|----------|-------------|------|
| POST | `/api/reports/eom/run` | Trigger EOM report manually | Yes |
| GET | `/api/reports/eom/preview` | Preview EOM report data | Yes |

### Scheduler Processes (`/api/processes`)
Managers and Administrators only; other users get 403 (the menu hides the page from them too).

| Method | Endpoint | Description | Auth |
|--------|----------|-------------|------|
| GET | `/api/processes` | List scheduler processes | Yes |
| POST | `/api/processes/{id}/activate` | Activate process | Yes |
| POST | `/api/processes/{id}/deactivate` | Deactivate process | Yes |
| POST | `/api/processes/{id}/run` | Run process manually. EOM Report runs synchronously (200). Draft Contract Purge returns `202 { status: "Started" }` and continues in the background (the Processes page follows it until it finishes); `409` while a run is in progress | Yes |
| POST | `/api/processes/{id}/cancel` | Cancel a running process (a running Draft Contract Purge stops after its current batch) | Yes |

### Utility Endpoints
| Method | Endpoint | Description | Auth |
|--------|----------|-------------|------|
| GET | `/whoami` | Get current user info | No |
| GET | `/api/email-health` | Email service health check | Yes |
| POST | `/api/log-client-error` | Browser error reporting to the event log (user taken from session, max 30 requests/min per client) | No |

---

## Frontend Pages

### Public Pages (Customer-Facing)
| Page | Route | Description |
|------|-------|-------------|
| `home.html` | `/home` | 🏠 Landing page with hero, featured products, reviews, FAQ |
| `about.html` | `/about` | ℹ️ Company story, mission, team information |
| `address.html` | `/address` | 📍 Store locations with addresses and working hours |
| `collections.html` | `/collections` | 👗 Product catalog with filters (size, color, price) |
| `login.html` | `/login` | 🔐 Customer login form |
| `reset-password.html` | `/reset-password?token=X` | 🔑 Password reset form |
| `terms.html` | `/terms` | 📜 Terms and conditions |
| `privacy.html` | `/privacy` | 🔒 Privacy policy |

### Key Frontend Features

#### Home Page (`home.html`)
- **Hero Section**: Animated gradient background, CTA button "Купи Сада"
- **Featured Products**: 4-card carousel with hover effects
- **Customer Reviews**: Star ratings, testimonials carousel
- **Trust Signals**: Quality guarantee, free shipping, secure payment badges
- **FAQ Accordion**: Common questions with expandable answers
- **Newsletter Signup**: Email capture for promotions

#### Collections Page (`collections.html`)
- **Filter Sidebar**: Size chips, color swatches, price range slider
- **Sort Options**: By price, name, newest
- **Product Grid**: 4-column responsive grid
- **Pagination**: Page numbers with arrows
- **Quick View**: Product preview modal
- **Image Zoom**: Click to enlarge product photos

### Authenticated Pages (Customer)
| Page | Route | Description | Role |
|------|-------|-------------|------|
| `contract-details.html` | `/contracts/{id}` | 📄 Order details with items | Any signed-in |
| `contractshistory.html` | `/contractshistory` | 📚 Order history and cart (draft order) | Customer |
| `contractshistory-details.html` | `/contractshistory/{id}` | 📜 Order details, save/submit | Customer |
| `profile.html` | `/profile` | 👤 Account settings, address management | Any signed-in |

### Admin Pages (Staff Only)
| Page | Route | Description | Role |
|------|-------|-------------|------|
| `contracts.html` | `/contracts` | 📋 Orders management | Worker+ |
| `products.html` | `/products` | 📦 Product CRUD management | Worker+ |
| `product-details.html` | `/products/{id}`, `/products/new` | 🔍 Product editor (variants, stock, photos) | Worker+ |
| `notes.html` | `/notes` | 📝 Product descriptions editor | Worker+ |
| `users.html` | `/users` | 👥 User management | Manager+ |
| `tasks.html` | `/tasks` | ✅ Task/approval workflow | Any signed-in |
| `eventlog.html` | `/eventlog` | 📊 System event audit log | Manager+ |
| `processlog.html` | `/processlog` | 🕒 System process log | Manager+ |
| `processes.html` | `/processes` | ⚙️ Scheduler processes | Manager+ |
| `approvalrules.html` | `/approvalrules` | 📋 Approval rules config | Manager+ |
| `changestore.html` | `/changestore` | 🏪 Store information editor | Manager+ |

### Payment Pages
| Page | Route | Description |
|------|-------|-------------|
| `payments-return-success.html` | `/payments-return-success` | Payment success return |
| `payments-return-cancel.html` | `/payments-return-cancel` | Payment cancelled return |
| `payments-mock.html` | `/payments-mock` | Mock payment page (testing) |

---

## Services

### Cart Services
| Service | Description |
|---------|-------------|
| `CartService` | Manages cart operations via draft contracts |
| `AnonCartCacheService` | In-memory cache for anonymous cart items |
| `CartMergeService` | Merges anonymous cart into user's draft on login |
| `SessionBridgeService` | Handles pending add-to-cart across login |

### Product Services
| Service | Description |
|---------|-------------|
| `ProductQueryService` | Product queries (cards, filters, variants, availability) |
| `VariantAvailabilityService` | Checks variant stock across stores |

### Payment Services
| Service | Description |
|---------|-------------|
| `IPaymentService` / `PaymentService` | Payment intent creation and callback handling |
| `IWspayClient` / `WspayClient` | WSPay gateway integration |
| `StubWspayClient` | Test double for payment gateway |

### Workflow Services
| Service | Description |
|---------|-------------|
| `ContractItemWorkflowService` | Contract item state transitions |
| `WriteOffApprovalTaskService` | Creates approval tasks for write-offs |

### Email Services
| Service | Description |
|---------|-------------|
| `IEmailService` / `EmailService` | SMTP email sending via MailKit |
| `ForgotPasswordService` | Password reset email workflow |

### Background Services
| Service | Description |
|---------|-------------|
| `EomReportService` | End-of-Month report generation |
| `EomReportScheduler` | Background scheduler for EOM reports |
| `EomReportPdfRenderer` | PDF generation for EOM reports |
| `DraftContractPurgeService` | Cleans up expired draft contracts |
| `DraftContractPurgeScheduler` | Background scheduler for draft purge |

### Notification Services
| Service | Description |
|---------|-------------|
| `INotificationService` / `NotificationService` | In-app notifications |

---

## Authentication & Authorization

### Authentication
- **Cookie-based** using ASP.NET Core Cookie Authentication
- Session persisted for 8 hours with refresh
- Temp password flow forces password change on first login
- Password reset via email token (15-minute expiry)
- Login returns the same message for an unknown username and a wrong password
- Legacy unsalted SHA-256 password hashes are upgraded to PBKDF2 on the next successful login
- Opening `/login` with a valid session redirects to `/home`; an expired/invalid auth cookie shows the login form

### Page Access (server-side)
Protected HTML pages are checked on the server (`Infrastructure/PageAccessGuard.cs`) after URL rewriting, so both
`/contracts` and a direct `/contracts.html` request are covered. Not signed in → redirect to `/login`
(401 for API-style requests); wrong role → redirect to `/home`.

| Pages | Allowed roles |
|-------|---------------|
| contracts, products, product-details, notes | Worker, Manager, Admin |
| users, eventlog, changestore, processlog, approvalrules, processes | Manager, Admin |
| contractshistory, contractshistory-details | Customer |
| contract-details, profile, tasks | Any signed-in user |

### Password Policy
- Minimum 8 characters
- At least one uppercase letter
- At least one digit
- Cannot reuse current password on reset

### User Roles
| Role | ID | Permissions |
|------|-----|-------------|
| Customer | 5 | View own contracts, profile, browse products |
| Worker | 6 | View assigned tasks, contracts |
| Manager | 7 | All worker permissions + manage products, users, tasks |
| Administrator | 8 | Full system access |

### Authorization Checks
```csharp
UserContextHelper.CanManageProducts(HttpContext) // Worker, Manager or Admin (same as IsStaff)
UserContextHelper.IsManagerOrAdmin(HttpContext)  // Manager or Admin only
UserContextHelper.IsAdministrator(HttpContext)   // Admin only
UserContextHelper.GetCurrentUserId(HttpContext)  // Current user ID
```

### Special Account Behaviors
- **Team/Group accounts** (`is_group = true`) cannot sign in by any flow (login, temporary-password change, password reset) and do not receive reset links
- **Deactivated accounts** are blocked from login, temporary-password change and password reset
- **System user** (ID=2) is reserved for automated processes

---

## Key Features

### 1. Contract Lifecycle
```
Draft → Submitted → Accepted/PartiallyAccepted/Rejected → InProgress → Completed → Dispatched → Delivered
                                                                                              ↓
                                                      Returned → WrittenOff → Refunded        │
                                                                                              ↓
                                                                                          Cancelled
```

### 2. Product Management
- Products with multiple variants (size/color combinations)
- Per-variant pricing
- Inventory tracked per store location
- Product photos per variant
- Activation/deactivation without deletion

### 3. Shopping Cart
- **Authenticated users**: Cart stored as Draft contract
- **Anonymous users**: Cart stored in memory cache with cookie ID
- **Session bridging**: Pending add-to-cart preserved across login
- **Cart merge**: Anonymous cart merged into user's draft on login

### 4. Payment Processing
- WSPay integration for online payments
- Cash-on-Delivery (COD) option
- Payment status tracking
- Idempotent callback handling
- Amount/currency verification

### 5. Task Management
- Priority levels: Urgent, High, Normal, Low
- Status workflow: NotStarted → Started → Approved/Rejected/Cancelled/Completed/Failed
- Automatic task creation for write-off approvals
- Contract-linked tasks

### 6. Approval Rules
- Configurable rules for write-offs and refunds
- Amount thresholds
- Percentage thresholds
- Assigned approvers (a user or a team); only that team or an administrator can approve or reject the request
- The request details (e.g. the refund amount in the task comments) cannot be edited
- Once WSPay has returned the money, the refund is always recorded (also if the browser disconnected meanwhile)

### 7. Reporting
- End-of-Month (EOM) reports
- PDF generation with QuestPDF
- Scheduled and manual execution
- Report summaries by status

### 8. Background Jobs
- **EOM Report Scheduler**: Generates monthly reports automatically
- **Draft Contract Purge**: Deletes active Draft contracts that have not been changed for more than 30 days
  (`COALESCE(last_updated_dt, input_dt)`), with their items, notes, tasks and payments. Runs daily at 03:00 and can be
  started manually on the Processes page (it then runs in the background). Each run creates a system task
  (Process Log) with the final status: Successful, Successful Nothing Processed, Warning (some contracts could not be
  deleted), Failed or Cancelled. A run that is rejected because another run is in progress does not touch the process
  record; the scheduler then moves `next_run_dt` to the next 03:00. On application shutdown a running purge stops,
  records the status Failed ("interrupted"), and the host waits for that before exiting; the next run continues.

### 9. Event Logging
- Three log levels: Information, Warning, Error
- Full stack trace capture for errors
- User association
- CSV export with timestamp

### 10. Store Management
- Multiple store locations
- Store details (address, phone, email, hours)
- Per-store inventory
- Working hours editor

---

## Data Transfer Objects (DTOs)

### Authentication
| DTO | Purpose |
|-----|---------|
| `LoginDto` | Login request (code, password) |
| `RegisterDto` | Registration request |
| `ChangeTempPasswordDto` | Temporary password change |

### Profile
| DTO | Purpose |
|-----|---------|
| `ProfileDto` | User profile response |
| `ProfileUpdateDto` | Profile update request |

### Users
| DTO | Purpose |
|-----|---------|
| `UserCreateDto` | New user creation |
| `UserUpdateDto` | User update request |

### Products
| DTO | Purpose |
|-----|---------|
| `ProductDto` | Product details |
| `ProductCardDto` | Product card for catalog |
| `VariantsDto` | Variant sizes/colors |
| `VariantSelectionDto` | Variant lookup result |
| `AvailabilityDto` | Stock availability per store |

### Cart
| DTO | Purpose |
|-----|---------|
| `AddToCartRequest` | Add to cart request |
| `AddToCartResponse` | Add to cart response |

### Contracts
| DTO | Purpose |
|-----|---------|
| `ContractItemUpdateDto` | Update contract line item |
| `WorkflowDto` | State change workflow data |

### Tasks
| DTO | Purpose |
|-----|---------|
| `SetTaskStatusDto` | Task status update |
| `UpdateTaskDto` | Task update request |

### Notes
| DTO | Purpose |
|-----|---------|
| `NoteDto` | Note data |

### Stores
| DTO | Purpose |
|-----|---------|
| `StoreUpdateDto` | Store update request |

### Error Handling
| DTO | Purpose |
|-----|---------|
| `ClientErrorDto` | Client error response |

---

## Helper Classes

### Enumerations (`GlobalEnums.cs`)
```csharp
EventType: Information(2), Warning(3), Error(4)
UserRole: Customer(5), Worker(6), Manager(7), Administrator(8)
ContractState: Draft(9) through Refunded(21)
ProductStateInOrder: Draft(22), Submitted(23), Accepted(24), Rejected(25)
TaskPriority: Urgent(26), High(27), Normal(28), Low(29)
TaskStatus: NotStarted(30) through SuccessfulNothingProcessed(39)
ApprovalRuleContext: RefundPayment(41), ContractWriteOff(42)   // lookup_set ids used by seed.sql and the Approval Rules page
```

### Utility Helpers
| Helper | Purpose |
|--------|---------|
| `PasswordHelper` | Password hashing (BCrypt) and verification |
| `PhoneHelper` | Serbian phone number normalization |
| `DateRangeHelper` | Date range calculations |
| `LookupHelper` | Lookup value resolution |
| `LoggerHelper` | Event logging to database |
| `QuerySorting` | Dynamic query sorting extension |

### Infrastructure
| Class | Purpose |
|-------|---------|
| `JsonResultHelper` | Stable JSON serialization |
| `UserContextHelper` | User context extraction from claims |
| `StreamJsonOutputFormatter` | Streaming JSON output |

---

## Testing

### Test Project
Location: `Tests/OnlineContract.Tests.csproj`

### Test Categories
| Category | Description |
|----------|-------------|
| API Tests | Controller endpoint testing |
| Service Tests | Business logic unit tests |
| Integration Tests | End-to-end workflow tests |
| UI Tests | Frontend interaction tests |

### Key Test Files
| File | Coverage |
|------|----------|
| `ContractsListTests.cs` | Contract listing and filtering |
| `ContractDetailsTests.cs` | Contract detail operations |
| `ContractStateWorkflowTests.cs` | State transitions |
| `CartBadgeApiTests.cs` | Cart functionality |
| `PaymentsCallbackHardenedTests.cs` | Payment callback security |
| `WspaySignatureTests.cs` | WSPay signature verification |
| `ProfileTests.cs` | Profile operations |
| `TasksApiTests.cs` | Task management |
| `ForgotPasswordTests.cs` | Password reset flow |
| `EomReportServiceTests.cs` | EOM report generation |
| `DraftContractPurgeServiceTests.cs` | Draft cleanup |
| `PageAccessGuardTests.cs` | Server-side page access by role, `/login` redirect |
| `AuthSecurityTests.cs` | Registration roles, login messages, legacy hash upgrade |
| `UsersApiSecurityTests.cs` | Users API authorization (Manager/Admin rules) |
| `PaymentsWebhookTests.cs` | Signed legacy payment webhook |
| `PaymentIntentReuseTests.cs` | One payable request per contract |
| `SchemaMappingTests.cs` | EF model vs `Database/schema.sql` (columns, text lengths) |
| `TaskEditRightsAndRefundApprovalTests.cs` | Task edit rights, refund approval rollback |
| `ContractsExportAndProcessLogTests.cs` | Contract export by role, CSV formula guard, Process Log paging |
| `ApprovalRulesAndProcessesAccessTests.cs` | Approval Rules and Processes pages and APIs: Manager/Admin only (Worker, Customer, anonymous denied, no side effects); the pages are sent with `Cache-Control: no-store` |
| `ProcessLogApiTests.cs` | Process Log API: access, filters, cancel, status text from the TaskStatus lookup |
| `ContractIdFilterTests.cs` | Validation of the Contracts grid Contract ID filter |
| `ContractsGridApiTests.cs` | Contracts grid API: Contract ID filter, who sees which contracts in the grid and the export (every role, unusual claims, anonymous), invalid State and dates rejected, Refunded Date, date column sorting (NULL and 1900-01-01 dates) |
| `SqlServer/DraftPurgeSqlServerTests.cs` | Real SQL Server: schema/seed scripts, purge, manual run, scheduler, item workflow function |
| `SqlServer/ContractsGridSqlServerTests.cs` | Real SQL Server: sorting of every Contracts column before paging (allocation status, name collation, contract state in workflow order), Refunded Date from `refunded_dt`, every filter value sent as a parameter, Contract ID filter combined with the other filters (AND), State labels from `lookup_set`, export = all grid pages for the same user and filters |
| `SqlServer/ProcessLogSqlServerTests.cs` | Real SQL Server: Process Log status from `task.status` and its text from `lookup_set` |
| `Tests/js/shared.test.mjs` | `shared.js` in jsdom (auth user id, store details payload, menu entries by role, Enter-to-search helper) |
| `Tests/js/pages.test.mjs` | Pages in jsdom: popups close and grids refresh on OK/Save, errors keep popups open, user content rendered as text, Process Log status column and search on opening, Enter in every search filter, Contracts ID filter/sorting/Refunded Date |

### Test Infrastructure
| Class | Purpose |
|-------|---------|
| `WebAppFactory.cs` | Test application factory |
| `TestDataSeeder.cs` | Test data setup |
| `TestUsers.cs` | Creates isolated users (the SQLite test database is shared between test classes) |
| `SqlServer/SqlServerTestDatabase.cs` | Creates a temporary database from `schema.sql` + `seed.sql` (run like `sqlcmd` without `-I`) and drops it afterwards; `[SqlServerFact]`/`[SqlServerTheory]` tests are skipped when SQL Server is not reachable (default `localhost`, Windows auth; override with `ONLINECONTRACT_TEST_SQLSERVER`); with `ONLINECONTRACT_REQUIRE_SQLSERVER=true` (CI) they are never skipped and fail when SQL Server is unavailable |

### Running Tests
```bash
dotnet test --configuration Debug
node --test "Tests/js/*.test.mjs"   # requires `npm install` (jsdom)
```

---

## Configuration

### appsettings.json Keys
```json
{
  "ConnectionStrings": {
    "DefaultConnection": "Server=...;Database=OnlineContract;..."
  },
  "AppOrigin": "https://your-domain.com",
  "GMAIL_USER": "user@gmail.com",
  "GMAIL_APP_PASSWORD": "app-specific-password",
  "Payments": {
    "Enabled": "true",
    "WSPay": {
      "Environment": "Production|Sandbox|Testing",
      "ShopId": "...",
      "SecretKey": "...",
      "Currency": "RSD",
      "UseMinorUnits": "true",
      "WebhookSecret": "..."
    }
  },
  "ReportSettings": {
    "OutputDirectory": "./reports",
    "ScheduleTime": "02:00"
  },
  "ProductImages": {
    "Path": "C:\\Projects\\Build\\InstallDocs"
  }
}
```

- `Payments:WSPay:WebhookSecret` also signs the legacy `/api/payments/webhook`; leave it empty to disable that endpoint.
- `ProductImages:Path` is the folder for uploaded product photos, served under `/product-images`. It is created on startup
  if missing (default `C:\Projects\Build\InstallDocs`).

### Environment Variables
- `ASPNETCORE_ENVIRONMENT`: Development, Staging, Production, Testing
- `GMAIL_USER`: Email sender address
- `GMAIL_APP_PASSWORD`: Gmail app-specific password
- `APP_ORIGIN`: Application base URL for email links

---

## Deployment Notes

### Prerequisites
1. SQL Server database with schema applied
2. .NET 9.0 Runtime
3. SMTP credentials for email
4. WSPay merchant account (production)

### Database Setup
```bash
# Apply schema (creates the database if missing; safe to run again)
sqlcmd -S server -i Database/schema.sql

# Apply seed data (safe to run again; note that it resets lookups and approval rules to the seed values)
sqlcmd -S server -i Database/seed.sql
```
Both scripts set `QUOTED_IDENTIFIER` and `ANSI_NULLS` ON themselves, so they also work with `sqlcmd` without `-I`.
If the Draft Contract Purge fails with *"DELETE failed because the following SET options have incorrect settings:
'QUOTED_IDENTIFIER'"*, the procedure was created with `QUOTED_IDENTIFIER OFF`: run `Database/schema.sql` again
(or only its "6. Stored Procedures" section). The purge checks this before it starts and reports it in the Process Log.

### Build & Run
```bash
dotnet build --configuration Release
dotnet run --configuration Release
```

---

## Frontend JavaScript Architecture

### Core Modules

| Module | File | Purpose |
|--------|------|---------|
| Shared | `js/shared.js` | Navbar, auth checks, utilities |
| API Client | `js/api.js` | API request wrapper |
| Cart | `js/cart.js` | Cart operations |
| Products | `js/products.js` | Product grid, filters |
| Auth | `js/auth.js` | Login, registration |

### Toast Notifications
```javascript
// Success notification
showNotification('Производ је додат у корпу!', 'success');

// Error notification
showNotification('Дошло је до грешке', 'error');

// Warning notification
showNotification('Молимо попуните сва поља', 'warning');
```

### Loading States
```javascript
// Show loading overlay
showLoading();

// Hide loading overlay
hideLoading();
```

### API Request Pattern
```javascript
async function fetchProducts(filters) {
    showLoading();
    try {
        const response = await fetch('/api/products/cards?' + new URLSearchParams(filters));
        if (!response.ok) throw new Error('Network error');
        return await response.json();
    } catch (error) {
        showNotification('Грешка при учитавању', 'error');
        throw error;
    } finally {
        hideLoading();
    }
}
```

---

## Localization

The application is localized for Serbian (Latin) language:

| English | Serbian |
|---------|---------|
| Add to Cart | Додај у корпу |
| Buy Now | Купи Сада |
| Products | Производи |
| My Orders | Моје наруџбе |
| Profile | Профил |
| Login | Пријава |
| Logout | Одјава |
| Size | Величина |
| Color | Боја |
| Price | Цена |
| Quantity | Количина |

---

## Security Considerations

### Input Validation
- All API endpoints validate input using Data Annotations
- SQL injection prevented via Entity Framework parameterized queries
- XSS prevented via automatic HTML encoding

### Authentication Security
- Passwords hashed with BCrypt (cost factor: 12)
- Session cookies: HttpOnly, Secure, SameSite=Strict
- CSRF protection via anti-forgery tokens
- Rate limiting on login attempts

### Payment Security
- WSPay signature verification on callbacks
- Amount/currency validation before marking as paid
- Idempotent callback handling
- PCI compliance via payment gateway

---

*Documentation last updated: January 2026*
*KidzStyle - Making childhood colorful! 👶🌈*

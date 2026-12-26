# 👶 KidzStyle · Online Store for Children's Clothing

<p align="center">
  <img src="wwwroot/resources/icons/tshirt.svg" alt="KidzStyle Logo" width="120" height="120">
</p>

<p align="center">
  <strong>🌸 Adorable, Comfortable, and Colorful Kids Fashion 🌸</strong>
</p>

<p align="center">
  <a href="#features">Features</a> •
  <a href="#demo">Screenshots</a> •
  <a href="#tech-stack">Tech Stack</a> •
  <a href="#getting-started">Getting Started</a> •
  <a href="#api-documentation">API</a> •
  <a href="#license">License</a>
</p>

---

## 🎯 About

**KidzStyle** is a modern, full-stack e-commerce platform designed specifically for children's clothing retail. Built with love for parents who want the best for their little ones, our platform offers a delightful shopping experience with a beautiful pastel-themed interface.

### 🌟 Why KidzStyle?

- 👕 **Quality First** – Premium, safe materials for sensitive kids' skin
- 🚚 **Free Shipping** – On orders over 4000 RSD
- ↩️ **Easy Returns** – 30-day hassle-free return policy
- 🛡️ **Secure Payments** – WSPay integration for safe transactions
- 📱 **Responsive Design** – Beautiful on desktop, tablet, and mobile

---

## ✨ Features

### 🛒 Shopping Experience
| Feature | Description |
|---------|-------------|
| **Product Catalog** | Browse collections with filters by size, color, and price |
| **Product Variants** | Multiple sizes (0-24M, 2T-14, 4-16) and colors per product |
| **Shopping Cart** | Persistent cart for logged-in users, session-based for guests |
| **Quick Checkout** | Streamlined checkout process with WSPay integration |
| **Wishlist** | Save favorite items for later |

### 👤 User Features
| Feature | Description |
|---------|-------------|
| **User Registration** | Easy sign-up with email verification |
| **Profile Management** | Update personal info, addresses, and preferences |
| **Order History** | Track all past and current orders |
| **Password Recovery** | Secure password reset via email |

### ⭐ Customer Engagement
| Feature | Description |
|---------|-------------|
| **Product Reviews** | Star ratings (1-5) with comments |
| **Review Summary** | Average rating display on home page |
| **Anonymous Reviews** | Guests can leave reviews too |
| **Contact Form** | Direct communication with support |

### 🔧 Admin Dashboard
| Feature | Description |
|---------|-------------|
| **User Management** | Create, edit, activate/deactivate users |
| **Product Management** | Full CRUD for products and variants |
| **Order Management** | Process orders through workflow states |
| **Inventory Tracking** | Monitor stock per store/variant |
| **Task Management** | Internal task system with priorities |
| **Event Logging** | Comprehensive audit trail |
| **Scheduled Jobs** | EOM reports, draft cleanup |

---

## 📸 Demo

### Home Page
The home page features a beautiful hero section, featured products, trust signals, FAQ, and customer reviews.

```
┌─────────────────────────────────────────────────────────────┐
│  🏠 KidzStyle                    [Sign In] [Log In]         │
├─────────────────────────────────────────────────────────────┤
│                                                             │
│     ✨ Discover Adorable Kids Clothing ✨                   │
│     Comfy, colorful styles for babies, kids, and teens      │
│                                                             │
│     [Browse Catalog]     [Contact Us]                       │
│                                                             │
│  🚚 Free Shipping   ✓ Quality Guaranteed   👶 Safe Materials │
│                                                             │
├─────────────────────────────────────────────────────────────┤
│  ┌─────────────┐  ┌─────────────┐  ┌─────────────┐         │
│  │ New Arrivals│  │ Baby Toddler│  │ Kids Teens  │         │
│  │ 🔥 Editor's │  │ 🏆 Top Pick │  │ 👍 Recommend│         │
│  │    Pick     │  │             │  │             │         │
│  │ From $9.99  │  │ From $6.99  │  │ From $12.99 │         │
│  │ [Add to Cart│  │ [Add to Cart│  │ [Add to Cart│         │
│  └─────────────┘  └─────────────┘  └─────────────┘         │
├─────────────────────────────────────────────────────────────┤
│  ⭐ Customer Reviews                    ★★★★★ 4.7 (156)     │
│  ┌──────────────────────────────────────────────────────┐  │
│  │ [Leave a Review]  ★★★★☆                              │  │
│  └──────────────────────────────────────────────────────┘  │
└─────────────────────────────────────────────────────────────┘
```

### Collections Page
Modern product grid with advanced filtering and pagination.

```
┌─────────────────────────────────────────────────────────────┐
│  Filters: [Size ▼] [Color ▼] [Price: $0-$100] [Sort ▼]     │
│           [Apply Filters]  [Reset]                          │
├─────────────────────────────────────────────────────────────┤
│  ┌──────────┐  ┌──────────┐  ┌──────────┐  ┌──────────┐    │
│  │   📷     │  │   📷     │  │   📷     │  │   📷     │    │
│  │ T-Shirt  │  │  Dress   │  │  Jeans   │  │ Sweater  │    │
│  │ $12.99   │  │ $24.99   │  │ $19.99   │  │ $29.99   │    │
│  │ [🛒 Add] │  │ [🛒 Add] │  │ [🛒 Add] │  │ [🛒 Add] │    │
│  └──────────┘  └──────────┘  └──────────┘  └──────────┘    │
│                                                             │
│         [◀ Prev]  Page 1 of 5  [Next ▶]                    │
│              [10] [20] [50] per page                        │
└─────────────────────────────────────────────────────────────┘
```

---

## 🛠️ Tech Stack

### Backend
| Technology | Usage |
|------------|-------|
| **ASP.NET Core 9.0** | Web API framework |
| **Entity Framework Core** | ORM for database operations |
| **Microsoft SQL Server** | Primary database |
| **SQLite** | Test database |
| **MailKit/MimeKit** | Email sending |
| **QuestPDF** | PDF report generation |
| **xUnit** | Unit and integration testing |

### Frontend
| Technology | Usage |
|------------|-------|
| **HTML5** | Semantic markup |
| **TailwindCSS** | Utility-first CSS |
| **DaisyUI** | Component library |
| **Vanilla JavaScript (ES6+)** | Client-side logic |
| **Google Material Icons** | Icon set |
| **Poppins Font** | Typography |

### Infrastructure
| Technology | Usage |
|------------|-------|
| **Cookie Authentication** | User sessions |
| **WSPay Gateway** | Payment processing |
| **Background Services** | Scheduled jobs |

---

## 📁 Project Structure

```
OnlineContract/
├── 📂 Controllers/           # API endpoints (25+ controllers)
│   ├── AuthController.cs     # Login, register, password reset
│   ├── ProductsController.cs # Product CRUD
│   ├── CartController.cs     # Shopping cart
│   ├── ContractsController.cs# Order management
│   ├── ReviewsController.cs  # Customer reviews
│   └── ...
├── 📂 Data/                  # Database context
│   ├── AppDbContext.cs       # EF Core DbContext
│   └── UserRepository.cs     # User data access
├── 📂 Database/              # SQL scripts
│   ├── schema.sql            # Full database schema
│   ├── seed.sql              # Sample data
│   └── migrations/           # Incremental updates
├── 📂 Dtos/                  # Data Transfer Objects
├── 📂 Helpers/               # Utility classes
│   ├── PaginationHelper.cs   # Pagination utilities
│   ├── ResponseHelper.cs     # API response helpers
│   ├── GlobalEnums.cs        # Application enums
│   └── ...
├── 📂 Infrastructure/        # Cross-cutting concerns
│   ├── UserContextHelper.cs  # User authentication helpers
│   └── JsonResultHelper.cs   # JSON serialization
├── 📂 Models/                # Entity models (18 tables)
├── 📂 Services/              # Business logic
│   ├── CartService.cs        # Cart operations
│   ├── EmailService.cs       # Email sending
│   ├── PaymentService.cs     # Payment processing
│   └── ...
├── 📂 Tests/                 # 182+ test cases
│   ├── WebAppFactory.cs      # Test server setup
│   └── *Tests.cs             # Test files
├── 📂 wwwroot/               # Static files
│   ├── css/                  # Stylesheets
│   │   ├── theme-pastel.css  # Main theme (776 lines)
│   │   └── home.css          # Home page styles
│   ├── js/                   # JavaScript modules
│   │   └── shared.js         # Common utilities
│   ├── resources/            # Static assets
│   │   ├── icons/            # SVG icons
│   │   ├── photos/           # Product photos
│   │   └── images/           # UI images
│   └── *.html                # HTML pages (20+ pages)
├── 📄 appsettings.json       # Configuration
└── 📄 OnlineContract.csproj  # Project file
```

---

## 🚀 Getting Started

### Prerequisites

- [.NET 9.0 SDK](https://dotnet.microsoft.com/download/dotnet/9.0)
- [SQL Server](https://www.microsoft.com/sql-server) (or LocalDB)
- [Node.js](https://nodejs.org/) (optional, for TailwindCSS rebuild)

### Installation

1. **Clone the repository**
   ```bash
   git clone https://github.com/your-org/KidzStyle.git
   cd KidzStyle
   ```

2. **Set up the database**
   ```bash
   # Create database and run schema
   sqlcmd -S localhost -d master -i Database/schema.sql
   
   # Optional: Load sample data
   sqlcmd -S localhost -d OnlineContract -i Database/seed.sql
   ```

3. **Configure the application**
   ```bash
   # Update connection string in appsettings.json
   # Or set environment variable:
   export ConnectionStrings__DefaultConnection="Server=localhost;Database=OnlineContract;..."
   ```

4. **Run the application**
   ```bash
   dotnet run
   ```

5. **Open in browser**
   ```
   https://localhost:5001  (HTTPS)
   http://localhost:5000   (HTTP)
   ```

### Development Commands

```bash
# Build the project
dotnet build

# Run with hot reload
dotnet watch run

# Run all tests (182 tests)
dotnet test

# Build TailwindCSS
npm run build:css

# Build for production
dotnet publish -c Release
```

---

## 📚 API Documentation

Full API documentation is available in [DOCUMENTATION.md](DOCUMENTATION.md).

### Quick Reference

| Category | Endpoints | Description |
|----------|-----------|-------------|
| **Auth** | 7 | Login, register, password reset |
| **Users** | 8 | User CRUD, activation |
| **Products** | 8 | Product catalog, variants |
| **Cart** | 5 | Shopping cart operations |
| **Contracts** | 10 | Order management |
| **Payments** | 4 | WSPay integration |
| **Reviews** | 4 | Customer reviews |
| **Tasks** | 6 | Internal task management |
| **Admin** | 15+ | Store, logs, processes |

### Example API Calls

```bash
# Get product catalog with filters
GET /api/products/cards?size=M&minPrice=10&maxPrice=50&page=1&pageSize=20

# Add to cart
POST /api/cart/add
Content-Type: application/json
{ "productVariantId": 123, "quantity": 2 }

# Submit a review
POST /api/reviews
Content-Type: application/json
{ "mark": 5, "comment": "Great quality!" }
```

---

## 🧪 Testing

The project includes **182 comprehensive tests**:

```bash
# Run all tests
dotnet test

# Run with verbose output
dotnet test --logger "console;verbosity=detailed"

# Run specific test category
dotnet test --filter "FullyQualifiedName~Reviews"
```

### Test Coverage

| Category | Tests | Description |
|----------|-------|-------------|
| Auth | 15 | Login, registration, password |
| Products | 25 | CRUD, variants, filtering |
| Cart | 20 | Add, update, checkout |
| Contracts | 30 | Orders, workflow, export |
| Reviews | 21 | Ratings, moderation |
| Tasks | 18 | Management, status |
| Other | 53 | Users, stores, payments |

---

## 🎨 UI/UX Design

### Color Palette (Pastel Theme)

```css
--clr-pink-50:   #fde2f0   /* Soft pink */
--clr-lilac-50:  #e8e2ff   /* Lavender */
--clr-mint-50:   #dff7ef   /* Mint green */
--clr-sky-50:    #dff1ff   /* Sky blue */
--clr-peach-50:  #ffe7db   /* Peach */
--brand-500:     #7a62ff   /* Primary purple */
```

### Design Principles

1. **Playful & Friendly** – Rounded corners, soft shadows, gradient accents
2. **Trust & Safety** – Clear trust signals, secure payment badges
3. **Easy Navigation** – Intuitive menus, clear CTAs
4. **Mobile First** – Responsive design for all devices
5. **Accessibility** – Respects `prefers-reduced-motion`, good contrast

---

## 📊 Database Schema

The system uses **18 core tables**:

### Core Entities
| Table | Purpose |
|-------|---------|
| `ax_user` | User accounts (all roles) |
| `product` | Product catalog |
| `product_variant` | Size/color variants with prices |
| `product_inventory` | Stock per store per variant |
| `contract` | Orders/contracts |
| `contract_det` | Order line items |
| `payment` | Payment records |
| `review` | Customer reviews |

### Supporting Tables
| Table | Purpose |
|-------|---------|
| `store` | Store locations |
| `note` | Product/contract notes |
| `task_item` | Internal tasks |
| `approval_rule` | Workflow rules |
| `lookup_set` | Status values |
| `event_log` | Audit trail |
| `scheduler_process` | Background jobs |
| `password_reset_token` | Password recovery |

---

## 🔄 Background Jobs

| Job | Schedule | Purpose |
|-----|----------|---------|
| **EOM Report** | Monthly (1st) | Generate PDF reports |
| **Draft Purge** | Daily (3am) | Clean old draft orders |

All jobs log to `event_log` table with `[Scheduler]` prefix.

---

## 🔐 Security

- **Cookie-based authentication** with secure, HTTP-only cookies
- **Role-based authorization** (Admin, Manager, Worker, Customer)
- **Password policies** (8+ chars, uppercase, digit required)
- **CSRF protection** via anti-forgery tokens
- **SQL injection prevention** via parameterized queries
- **XSS prevention** via input sanitization

---

## 🌐 Localization

- **UTF-8 Support** for Serbian Latin (č, ć, đ, š, ž)
- **Currency**: RSD (Serbian Dinar)
- **Date format**: yyyy-MM-dd HH:mm:ss

---

## 📝 Recent Updates (January 2026)

### ✨ New Features
- **Customer Reviews System** – Star ratings with moderation
- **Enhanced Scheduler Logging** – Detailed event logging
- **Code Refactoring** – Helper classes, cleaner code

### 🐛 Bug Fixes
- CSS compatibility fixes (webkit prefixes)
- TasksController code cleanup
- Pagination helper improvements

### 📈 Improvements
- **182 tests** all passing
- **Warning-free build** with `/warnaserror`
- Better code organization

---

## 📄 License

**Proprietary** – All rights reserved.

---

## 📞 Contact & Support

- **Email**: support@kidzstyle.rs
- **Phone**: +381 11 123 4567
- **Address**: Belgrade, Serbia

---

<p align="center">
  Made with 💜 for parents and kids everywhere
</p>

<p align="center">
  <img src="https://img.shields.io/badge/.NET-9.0-purple?style=flat-square&logo=dotnet" alt=".NET 9.0">
  <img src="https://img.shields.io/badge/TailwindCSS-3.x-38bdf8?style=flat-square&logo=tailwindcss" alt="TailwindCSS">
  <img src="https://img.shields.io/badge/Tests-182%20Passing-green?style=flat-square" alt="Tests">
  <img src="https://img.shields.io/badge/Build-Passing-brightgreen?style=flat-square" alt="Build">
</p>

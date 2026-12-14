# Sync events

Every event a NepPOS register sends to Head Office, with its fields and an example.
Change this file in the same pull request as the event (see [README.md](README.md#how-to-keep-it-documented)).
The C# types are in `src/NepPOS.Contracts/Sync/SyncEvents.cs`.

## Rules

- An event type's meaning never changes. A different payload shape gets a new `version`; old versions keep working.
- Fields are only ever **added**. Head Office must ignore fields it doesn't know.
- JSON is camelCase; money is AUD as a number with up to 2 decimals (prices up to 4); enums are text.
- Card details are the masked number and auth code only. A full card number is never sent.

## Envelope

Every event, whatever its type:

| Field | Type | Meaning |
| --- | --- | --- |
| `eventId` | GUID | Unique per event. Head Office ignores a repeat, so resending is always safe |
| `type` | text | One of the types below |
| `version` | number | Payload version for that type |
| `storeId`, `registerId` | text | Where it happened |
| `sequence` | number | 1, 2, 3… per register with no gaps. A gap means an event is missing |
| `occurredAtUtc` | date-time (UTC) | When it happened at the register |
| `payload` | object | The event's details (below) |

The register saves each event in the same database transaction as the sale or journal line it describes (table `OutboxMessages`), so an event exists exactly when its record does.

## `sale.completed` (version 1)

A sale was completed and has a tax invoice number.

| Field | Type | Meaning |
| --- | --- | --- |
| `saleId` | GUID | The sale's id at the register |
| `invoiceNumber` | number | Gapless per store |
| `createdAtUtc` | date-time | When the sale was started |
| `employeeId`, `employeeName` | number, text | Who made the sale |
| `total` | number | Receipt total, GST inclusive, before cash rounding |
| `gst` | number | GST included in `total` |
| `cashRounding` | number | 5c rounding on cash, e.g. `-0.02` |
| `lines[]` | list | `sku`, `name`, `category`, `quantity`, `unitPriceIncGst`, `gstRate` (0.10 = 10%), `lineTotalIncGst` |
| `payments[]` | list | `tender` (`Cash`, `Eftpos`), `amount` (kept), `tendered`, `change`, `authCode`, `cardType`, `maskedPan` |

```json
{
  "eventId": "5f0c2a8e-6a3e-4c1b-9a51-2d1c7e0b9f41",
  "type": "sale.completed",
  "version": 1,
  "storeId": "STORE-001",
  "registerId": "REG-001",
  "sequence": 1842,
  "occurredAtUtc": "2026-11-14T09:12:44Z",
  "payload": {
    "saleId": "8d1e5b7a-2f43-4c8e-9b0a-6a7c1d2e3f40",
    "invoiceNumber": 1001,
    "createdAtUtc": "2026-11-14T09:11:02+00:00",
    "employeeId": 1,
    "employeeName": "Owner",
    "total": 44.00,
    "gst": 4.00,
    "cashRounding": 0,
    "lines": [
      { "sku": "101", "name": "Heineken 6-Pack", "category": "Beer", "quantity": 2, "unitPriceIncGst": 22.00, "gstRate": 0.10, "lineTotalIncGst": 44.00 }
    ],
    "payments": [
      { "tender": "Eftpos", "amount": 44.00, "tendered": 44.00, "change": 0, "authCode": "851898", "cardType": "Mastercard", "maskedPan": "....1025" }
    ]
  }
}
```

## `journal.recorded` (version 1)

A line was written to the register's journal: sign-in and out, voids, removed lines, no sale, card problems, reprints, settings changes, X readings and Z reports.

| Field | Type | Meaning |
| --- | --- | --- |
| `journalId` | GUID | The journal line's id |
| `journalSequence` | number | The journal's own gapless number at that register |
| `eventType` | text | `SignIn`, `SignOut`, `SaleCompleted`, `SaleVoided`, `LineRemoved`, `CardDeclined`, `CardOutcomeUnknown`, `SaleSaveFailed`, `NoSale`, `DrawerOpened`, `ReceiptReprinted`, `SettingsChanged`, `XReport`, `ZReport` |
| `detail` | text | What the Journal screen shows |
| `employeeId`, `employeeName` | number, text | Who was signed in |
| `saleId`, `invoiceNumber` | GUID, number | The sale it is about, if any. For `ZReport`, `invoiceNumber` is the last invoice the Z covers |
| `amount` | number | Money involved, if any (for `ZReport`, the day's gross sales) |

```json
{
  "eventId": "0b6f3c2d-7e1a-4f59-8c3b-2a9d4e5f6a71",
  "type": "journal.recorded",
  "version": 1,
  "storeId": "STORE-001",
  "registerId": "REG-001",
  "sequence": 1843,
  "occurredAtUtc": "2026-11-14T13:02:10Z",
  "payload": {
    "journalId": "c3a1e2f4-5b6d-4e7f-8a9b-0c1d2e3f4a5b",
    "journalSequence": 977,
    "eventType": "ZReport",
    "detail": "Z #12: 142 sales, $6,843.55 gross, $1,812.30 cash",
    "employeeId": 1,
    "employeeName": "Owner",
    "saleId": null,
    "invoiceNumber": 1142,
    "amount": 6843.55
  }
}
```

## `product.changed` (version 1)

A product was added, edited or deactivated at a register (Manage → PLU), or the owner pressed **Send all products** on the Head Office screen. The payload is the **whole product as it is now**, so the newest event is always enough. Cost price goes only to the store's other tills (see below), never to the website.

| Field | Type | Meaning |
| --- | --- | --- |
| `productId` | GUID | The product's id in every system (`Product.SyncId` on the register; the register's own number stays local) |
| `name`, `category` | text | Name and department |
| `price` | number | Shelf price, AUD inc GST |
| `barcode`, `plu` | text | Main barcode and PLU, `null` when blank |
| `enableOnWebsite` | true/false | The register's "Enable on website" tick, a hint only: the website decides what it shows |
| `isActive` | true/false | `false` = deactivated at the register; stop selling it online too |
| `variants` | list | Other pack sizes: `packType` (`Single`, `Pack`, `SplitCase`, `SplitCase2`, `FullCase`), `barcode`, `plu`, `unitQuantity`, `price`, `isActive` |

```json
{
  "eventId": "5d2e8f1a-3b4c-4d5e-9f60-718293a4b5c6",
  "type": "product.changed",
  "version": 1,
  "storeId": "STORE-001",
  "registerId": "REG-001",
  "sequence": 1844,
  "occurredAtUtc": "2026-11-14T13:05:00Z",
  "payload": {
    "productId": "8f14e45f-ceea-4672-a4c8-1f0b6c2d3e4a",
    "name": "Heineken 6-Pack",
    "category": "Beer",
    "price": 23.50,
    "barcode": "9300000000011",
    "plu": "101",
    "enableOnWebsite": true,
    "isActive": true,
    "variants": [
      { "packType": "FullCase", "barcode": "9300000000099", "plu": null, "unitQuantity": 24, "price": 65.00, "isActive": true }
    ]
  }
}
```

Head Office keeps the latest copy per store (`CatalogItems`). A change that is older than the one it holds (it arrived late) is stored as an event but doesn't overwrite the newer product. A product with no `productId` or name, a negative price, or a field that is too long is rejected.

The website reads the catalog with `GET /api/v1/catalog/changes?storeId=…&after=N` (website key):

- returns products changed after change number `N`, oldest first, up to 500 (`limit`, max 1000);
- keep `next` and send it as `after` next time; while `more` is true, ask again straight away;
- `after=0` returns the whole catalog. Asking again from an older number is harmless: apply products by `productId`.

Types: `NepPOS.Contracts.Catalog` (`CatalogChanges`, `CatalogProduct`).

## `stock.changed` (version 1)

About once a minute the register queues one event for each product whose stock on hand moved since it was last sent (sales, deliveries, wastage, stocktakes, returns). The product remembers what was sent (`Product.StockSent`) in the same save, so each change goes once and a restart misses nothing.

```json
{ "productId": "6f1c…", "stockOnHand": 47 }
```

`stockOnHand` is in singles and can be negative (sold before a delivery was received). Head Office keeps the latest level per store and product (`StockLevels`); an older level that arrives late doesn't overwrite a newer one.

The website reads it with `GET /api/v1/stock/changes?storeId=…&after=N` (website key), paged exactly like the catalog: `levels` (`productId`, `stockOnHand`, `updatedAtUtc`, `changeNumber`), `next`, `more`. `after=0` returns every product's stock.

Types: `NepPOS.Contracts.Sync.StockChangedV1`, `NepPOS.Contracts.Catalog` (`StockChanges`, `StockLevel`).

## Returns on any till: `GET /api/v1/sync/sales/find`

A receipt's barcode ("RT002-19") names the register part and invoice number. A register that is handed a receipt from another register asks Head Office: `GET /api/v1/sync/sales/find?register=002&invoice=19` (register key) answers with that sale on any register of the business (the caller's store first), the store's name, and `returned`: every line brought back so far, on any register (`lineId`, `storeId`, `registerId`, `quantity`). 404 = no such sale.

For this, `sale.completed` lines carry (from this version) `lineId`, `productId` (the product's id across systems, so the returning till restocks its own copy), `packUnits`, `discount`, `giftCardCode` and on a return `returnOfLineId`; the sale carries `returnOfSaleId`, and each payment its `reference` (the gift card or voucher code). Sales sent before that have no line ids, so they can only be returned on the register that made them.

## Shared between the registers of one store: products, stock and staff

A store can run several tills (REG-001, REG-002…; each PC's number is set on Manage → Head Office before it connects). Head Office passes these on to the **other registers of the same store**; a register ignores them from another store:

| Type | What the other tills do |
| --- | --- |
| `product.changed` | Add or update the product (by `productId`); the latest change wins. Extra fields for the tills only (null from older registers, then the till keeps its own): `isGstFree`, `costPrice`, `lastCost`, `pointsPerUnit`, `reorderPoint`, `reorderQuantity`, `imageUrl`, `extraBarcodes`, `packBarcodes` (`pack` = "Pack x6", `code`), and each variant's `name`. Head Office never gives these to the website. A product a till doesn't know, whose barcode or PLU it already has on its own product, is skipped (no two products with one barcode). |
| `stock.changed` | `delta`: how much stock moved on the sending till since it last sent (sales, deliveries, counts). The others **add** it, so two tills selling the same product both count. No `delta` (the first send, or an older register) = a level to start from. |
| `staff.changed` | `StaffChangedV1`: `staffId`, `fullName`, `pinHash` + `pinSalt` (the PIN never travels), `role`, `isActive`, phone, email, start date, hourly rate, avatar, `updatedUtc`. Newest edit wins. The same name set up on two tills before they were linked becomes one person: both keep the lower `staffId`. |

Nothing a till applies goes back into its own outbox, so changes never echo. The first time a till runs this version it sends every product and staff member once, so the other tills get the full list.

## Shared between registers: customers, accounts and gift cards

Three event types are passed on to the owner's **other** registers (every store and register of the same business), so a customer, their account and a gift card are the same everywhere:

| Type | Payload | How a register applies it |
| --- | --- | --- |
| `customer.changed` | `CustomerChangedV1`: the whole customer (`customerId`, `code`, `name`, phone, email, company, ABN, address, notes, `isAccount`, `creditLimit`, `termsDays`, `isActive`, `createdUtc`, `updatedUtc`) | Added, or replaced only if its `updatedUtc` is newer than the copy it holds (newest edit wins) |
| `account.entry` | `AccountEntryV1`: one line on a customer's account (`entryId`, `customerId`, `kind` = Charge / Payment / Credit / Adjustment, `amount` (positive = owes more), `saleId`, `invoiceNumber`, `atUtc`, `dueUtc`, `reference`, `note`) | Added once by `entryId`; the balance is the sum of the lines |
| `giftcard.moved` | `GiftCardMovedV1`: one change to a card (`code`, `kind` = GiftCard / StoreCredit, `amount` (positive = loaded), `saleId`, `invoiceNumber`, `atUtc`, `note`, `cancelled`) | Added once by the event's `eventId`; the balance is the sum of the movements |

Lines are append-only and identified by GUIDs, so copies never clash, whatever order they arrive in. Customer and card numbers are random (`CUST-` + 8 digits, `GC-`/`SC-` + 10 digits), so two stores creating them offline practically never pick the same one; if they do, the copy is renumbered.

A register reads them with `GET /api/v1/sync/shared?after=N` (register key), right after sending its own outbox:

- returns `SharedEventsResponse`: the shared events from other registers after Head Office's number `N`, oldest first, up to 500 each with its number (`id`) and the original envelope (with the sender's store and register codes);
- keep `lastId` and send it as `after` next time; while `more` is true, ask again straight away;
- a register never gets its own events back, nor sales or journal lines, nor anything from another business.

Changes made on the business's **website** (a customer signing up, a gift card spent or refunded online) are stored by Head Office as website events and come to every register in the same answer, numbered separately: send `afterWeb=W` too, and keep `lastWebId`. They arrive with `fromWebsite: true` and store/register `WEB` / `WEBSITE`.

### What the website can do (website key)

Head Office keeps its own copy of customers, account lines and gift cards from these events. The website reads it, and its changes become website events:

| Call | What it does |
| --- | --- |
| `GET /api/v1/customers/find?email=…` (or `phone=`) | The customer with that email: `CustomerAccount` (code, account settings, `balance`, `overdue`), or 404 |
| `POST /api/v1/customers` (`CustomerSignUp`) | A website sign-up: returns the customer with the same email if there is one, otherwise creates one for every register |
| `GET /api/v1/customers/{id}/account` | `CustomerStatementView`: the customer, their ageing and every account line, newest first |
| `GET /api/v1/giftcards/{code}` | `GiftCardView`: balance and whether it's active, or 404 |
| `POST /api/v1/giftcards/{code}/redeem` (`GiftCardChangeRequest`) | Spends from the card for an online order; 409 if it's cancelled or doesn't have enough. A retry with the same `requestId` changes nothing |
| `POST /api/v1/giftcards/{code}/refund` | Puts an amount back (an online order cancelled) |

Types: `NepPOS.Contracts.Accounts`.

A register that is offline keeps selling with what it has: a card spent at two stores while both are offline can end up below zero, which shows on the card in Manage → Gift cards & credit.

## Website orders: `order.placed` and `order.status` (version 1)

The website sends an order with `POST /api/v1/orders` (website key, `PlaceWebOrderRequest`): the store, the lines at the website's prices (fees are lines too; a line with no `productId` is rung up as a non-stock item), the total, and how it's paid: `prepaid` (card, gift card), `onAccount` (the customer's NepPOS account) and the rest at the store. Sending the same `orderId` again is harmless. An order on account is refused when it's over the customer's credit limit, counting their other open orders.

Head Office stores it as an `order.placed` website event; every register gets it with the shared events and keeps it only if `storeCode` is its own store.

```json
{ "orderId": "…", "storeCode": "STORE-001", "reference": "ORD20261125…", "customerName": "Sita", "fulfilment": "Pickup",
  "lines": [ { "productId": "6f1c…", "name": "Basmati Rice 5kg", "quantity": 2, "unitPrice": 14.99 } ],
  "total": 29.98, "prepaid": 29.98, "onAccount": 0 }
```

The register's **Web orders** screen moves it on, and every step is an `order.status` event (shared with the store's other registers, and applied to Head Office's copy): `Picking`, `Ready` (with what was found per line), `Completed` (with the final total, the invoice number and `refundDue`: prepaid money for items not supplied) or `Cancelled` (with the reason; everything prepaid is `refundDue`). Completing rings the order up as a normal sale (stock comes off; prepaid money is the tender "Paid online", the account part goes on the account).

The website follows its orders with `GET /api/v1/orders/changes?after=N` (`WebOrderChanges`: each changed order once, with its latest state) or `GET /api/v1/orders/{id}`. `POST /api/v1/orders/{id}/cancel` cancels an order the store hasn't started on (409 once it's being picked); the cancel reaches the registers as an `order.status` from the website. A completed or cancelled order never changes again.

Types: `NepPOS.Contracts.Orders`.

## Transfers between stores: `transfer.sent` and `transfer.received` (version 1)

Manage → Transfers sends stock to another of the owner's stores (`GET /api/v1/sync/stores` lists them). Sending takes the stock off at cost (`TransferOut`) and queues `transfer.sent` with each line's product id, barcode, PLU, quantity in singles and unit cost. The receiving store's registers keep it (if `toStore` is theirs) until someone counts it in: each line is matched to the product with the same id, else the same barcode, else the same PLU, and what arrived is added at the sender's cost (`TransferIn`). `transfer.received` goes back with the counted quantities, so the sender sees what arrived. Lines for products the receiving store doesn't stock are left out.

## How Head Office answers

`POST /api/v1/sync/events` takes up to 500 events (`{"events":[…]}`) and answers, per event:

- **accepted**: stored now;
- **duplicates**: already stored (a resend). The register marks both of these as sent;
- **rejected** (with a reason): for another store or register, a reused sequence number, or a bad envelope. It stays unsent at the register for a person to check.

`lastSequence` is the highest sequence Head Office holds for that register, so the register can see if anything is missing.

## Coming in later build steps

`points.changed` and the webhooks Head Office sends to the website are added here as they are built.

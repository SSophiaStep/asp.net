// =====================================================================
// Проєкт №3 — StayHub.Reviews (MongoDB)
// Крок 2. Тестові дані (ідемпотентно): фіксовані _id + replaceOne(..., { upsert: true })
// Повторний запуск НЕ створює дублікатів.
//
// Запуск:  mongosh "mongodb://localhost:27017" seed.js
// Ідентифікатори узгоджені з SQL-базами:
//   hotelId   -> StayHub_Catalog.Hotels.Id   (1 Буковина, 2 Карпатські Зорі, 3 Lviv Old Town Inn)
//   bookingId -> StayHub_Booking.Bookings.Id (BK-SEED-0005 = 5 після першого seed)
//   guestId   -> StayHub_Booking.Guests.Id   (1 Олена, 2 Андрій, 3 Ірина, 4 John)
// =====================================================================

const rdb = db.getSiblingDB("StayHub_Reviews");

function upsertAll(collection, docs) {
  let inserted = 0, updated = 0;
  for (const doc of docs) {
    const res = rdb.getCollection(collection).replaceOne({ _id: doc._id }, doc, { upsert: true });
    if (res.upsertedCount) inserted++; else if (res.modifiedCount) updated++;
  }
  print(`${collection}: inserted ${inserted}, updated ${updated}, total ${rdb.getCollection(collection).countDocuments()}`);
}

// ---------- фіксовані ідентифікатори ----------
const R1 = ObjectId("6750a0000000000000000001");
const R2 = ObjectId("6750a0000000000000000002");
const R3 = ObjectId("6750a0000000000000000003");
const R4 = ObjectId("6750a0000000000000000004");
const R5 = ObjectId("6750a0000000000000000005");
const D1 = ObjectId("6750d0000000000000000001");
const D2 = ObjectId("6750d0000000000000000002");
const M1 = ObjectId("6750e0000000000000000001");
const M2 = ObjectId("6750e0000000000000000002");
const M3 = ObjectId("6750e0000000000000000003");
const M4 = ObjectId("6750e0000000000000000004");
const M5 = ObjectId("6750e0000000000000000005");

// =====================================================================
// reviews — документи РІЗНОЇ структури в одній колекції
// =====================================================================
upsertAll("reviews", [
  // 1) «Повний» відгук: підтверджене проживання (bookingId + знімок stay),
  //    підоцінки, фото, вбудовані коментарі з відповіддю готелю, посилання на обговорення
  {
    _id: R1,
    hotelId: 1,
    hotelName: "Готель «Буковина»",            // денормалізовано з Каталогу
    roomTypeName: "Deluxe",                       // денормалізовано з Каталогу
    bookingId: 5,                                 // посилання на Booking (без FK)
    stay: { checkIn: ISODate("2026-11-01T00:00:00Z"), checkOut: ISODate("2026-11-05T00:00:00Z"), nights: 4 }, // знімок
    author: { guestId: 4, displayName: "John Smith", country: "GB" },  // вбудований об'єкт
    rating: 5,
    subRatings: { cleanliness: 5, location: 5, service: 4, value: 5 },
    title: "Чудовий готель у центрі",
    text: "Просторий номер, смачний сніданок, до Резиденції 5 хвилин пішки.",
    tripType: "family",
    photos: ["reviews/r1/room.jpg", "reviews/r1/view.jpg"],          // поле є лише в частини документів
    comments: [                                                       // вбудований масив
      { commentId: ObjectId("6750c0000000000000000001"), author: "Адміністрація готелю", kind: "hotelReply",
        text: "Дякуємо! Чекаємо на вас знову.", createdAt: ISODate("2026-11-06T09:00:00Z") },
      { commentId: ObjectId("6750c0000000000000000002"), author: "Олена", kind: "guest",
        text: "А паркінг є?", createdAt: ISODate("2026-11-07T12:30:00Z") }
    ],
    discussionId: D1,                              // reference на discussions
    helpfulVotes: 12,
    status: "published",
    language: "uk",
    createdAt: ISODate("2026-11-05T18:00:00Z"),
    updatedAt: ISODate("2026-11-07T12:30:00Z"),
    schemaVersion: 2
  },
  // 2) Короткий відгук без бронювання, фото та підоцінок (стара схема v1)
  {
    _id: R2,
    hotelId: 1,
    hotelName: "Готель «Буковина»",
    author: { guestId: 1, displayName: "Олена Коваль" },
    rating: 4,
    text: "Гарне розташування, але тонкі стіни.",
    status: "published",
    createdAt: ISODate("2026-10-12T10:00:00Z"),
    schemaVersion: 1
  },
  // 3) Відгук про шале з власним набором підоцінок і тегами
  {
    _id: R3,
    hotelId: 2,
    hotelName: "Карпатські Зорі",
    roomTypeName: "Family Chalet",
    author: { guestId: 2, displayName: "Андрій Мельник", country: "UA" },
    rating: 5,
    subRatings: { nature: 5, sauna: 5, wifi: 3 },
    title: "Казка в горах",
    text: "Шале з видом на гори, чан і сауна — відпочинок на 100%.",
    tripType: "friends",
    tags: ["mountains", "sauna", "pet-friendly"],
    comments: [],
    helpfulVotes: 3,
    status: "published",
    language: "uk",
    createdAt: ISODate("2026-09-20T08:15:00Z"),
    schemaVersion: 2
  },
  // 4) Англомовний відгук з оцінкою 3
  {
    _id: R4,
    hotelId: 3,
    hotelName: "Lviv Old Town Inn",
    author: { guestId: 4, displayName: "John Smith", country: "GB" },
    rating: 3,
    title: "Great location, noisy at night",
    text: "Right on Rynok square. Beautiful building, but street noise until 2 am.",
    tripType: "business",
    status: "published",
    language: "en",
    createdAt: ISODate("2026-08-03T21:40:00Z"),
    schemaVersion: 2
  },
  // 5) Відгук на модерації (не враховується в рейтингу)
  {
    _id: R5,
    hotelId: 1,
    hotelName: "Готель «Буковина»",
    author: { guestId: 3, displayName: "Ірина Бондар" },
    rating: 2,
    text: "Довго чекала на заселення.",
    moderation: { reason: "needs-verification", flaggedAt: ISODate("2026-11-20T10:00:00Z") },
    status: "pending",
    createdAt: ISODate("2026-11-20T09:55:00Z"),
    schemaVersion: 2
  }
]);

// =====================================================================
// discussions — гібрид: прев'ю останніх повідомлень вбудовано, повні — у messages
// =====================================================================
upsertAll("discussions", [
  {
    _id: D1,
    hotelId: 1,
    hotelName: "Готель «Буковина»",
    reviewId: R1,
    topic: "Паркінг і заїзд автомобілем",
    tags: ["parking", "car"],
    createdBy: { guestId: 1, displayName: "Олена Коваль" },
    messagesCount: 3,
    lastMessages: [
      { messageId: M1, author: "Олена Коваль",         text: "Чи є паркінг біля готелю?",            createdAt: ISODate("2026-11-07T12:35:00Z") },
      { messageId: M2, author: "Адміністрація готелю", text: "Так, закритий паркінг на 20 місць…",  createdAt: ISODate("2026-11-07T13:00:00Z") },
      { messageId: M3, author: "John Smith",           text: "Підтверджую, паркувався без проблем.", createdAt: ISODate("2026-11-08T08:10:00Z") }
    ],
    status: "open",
    createdAt: ISODate("2026-11-07T12:35:00Z"),
    lastActivityAt: ISODate("2026-11-08T08:10:00Z")
  },
  {
    _id: D2,
    hotelId: 2,
    hotelName: "Карпатські Зорі",
    topic: "Чи можна з собакою?",
    tags: ["pets"],
    createdBy: { guestId: 2, displayName: "Андрій Мельник" },
    messagesCount: 2,
    lastMessages: [
      { messageId: M4, author: "Андрій Мельник", text: "Чи можна заселитися з собакою середнього розміру?", createdAt: ISODate("2026-09-01T10:00:00Z") },
      { messageId: M5, author: "Карпатські Зорі", text: "Так, у шале A1, доплата 200 грн/доба.",            createdAt: ISODate("2026-09-01T11:20:00Z") }
    ],
    status: "closed",
    createdAt: ISODate("2026-09-01T10:00:00Z"),
    lastActivityAt: ISODate("2026-09-01T11:20:00Z")
  }
]);

// =====================================================================
// messages — reference на discussions; структура теж різна (attachments, replyTo, reactions)
// =====================================================================
upsertAll("messages", [
  { _id: M1, discussionId: D1, author: { guestId: 1, displayName: "Олена Коваль" },
    text: "Чи є паркінг біля готелю?", createdAt: ISODate("2026-11-07T12:35:00Z") },
  { _id: M2, discussionId: D1, author: { guestId: 0, displayName: "Адміністрація готелю" }, isStaff: true,
    text: "Так, закритий паркінг на 20 місць, 150 грн/доба. Бронювати не потрібно.", replyTo: M1,
    attachments: [{ url: "discussions/d1/parking-map.png", type: "image/png" }],
    createdAt: ISODate("2026-11-07T13:00:00Z") },
  { _id: M3, discussionId: D1, author: { guestId: 4, displayName: "John Smith", country: "GB" },
    text: "Підтверджую, паркувався без проблем.", reactions: { like: 4 },
    createdAt: ISODate("2026-11-08T08:10:00Z") },
  { _id: M4, discussionId: D2, author: { guestId: 2, displayName: "Андрій Мельник" },
    text: "Чи можна заселитися з собакою середнього розміру?", createdAt: ISODate("2026-09-01T10:00:00Z") },
  { _id: M5, discussionId: D2, author: { guestId: 0, displayName: "Карпатські Зорі" }, isStaff: true,
    text: "Так, у шале A1, доплата 200 грн/доба.", replyTo: M4, createdAt: ISODate("2026-09-01T11:20:00Z"),
    editedAt: ISODate("2026-09-01T11:25:00Z") }
]);

// =====================================================================
// hotelRatings — read-model, перераховується з reviews (той самий pipeline, що в queries.js)
// =====================================================================
rdb.reviews.aggregate([
  { $match: { status: "published" } },
  { $group: {
      _id: "$hotelId",
      hotelName: { $last: "$hotelName" },
      averageRating: { $avg: "$rating" },
      reviewsCount: { $sum: 1 },
      r1: { $sum: { $cond: [{ $eq: ["$rating", 1] }, 1, 0] } },
      r2: { $sum: { $cond: [{ $eq: ["$rating", 2] }, 1, 0] } },
      r3: { $sum: { $cond: [{ $eq: ["$rating", 3] }, 1, 0] } },
      r4: { $sum: { $cond: [{ $eq: ["$rating", 4] }, 1, 0] } },
      r5: { $sum: { $cond: [{ $eq: ["$rating", 5] }, 1, 0] } }
  } },
  { $project: {
      hotelName: 1,
      averageRating: { $round: ["$averageRating", 2] },
      reviewsCount: 1,
      distribution: { "1": "$r1", "2": "$r2", "3": "$r3", "4": "$r4", "5": "$r5" },
      updatedAt: "$$NOW"
  } },
  { $merge: { into: "hotelRatings", on: "_id", whenMatched: "replace", whenNotMatched: "insert" } }
]);
print(`hotelRatings: total ${rdb.hotelRatings.countDocuments()}`);
printjson(rdb.hotelRatings.find().sort({ _id: 1 }).toArray());

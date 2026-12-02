// =====================================================================
// Проєкт №3 — StayHub.Reviews (MongoDB) — контекст «Відгуки та обговорення»
// Крок 1. Колекції + JSON Schema Validation + індекси (ідемпотентно)
//
// Запуск:  mongosh "mongodb://localhost:27017" init.js
//
// Колекції (4):
//   reviews       — відгук гостя: вбудовані author/stay/subRatings/comments (embedding),
//                   hotelId/bookingId — посилання на інші сервіси (без FK),
//                   discussionId — reference на discussions;
//                   різні документи мають різні набори полів (гнучка схема).
//   discussions   — Q&A-гілки про готель: ГІБРИД — вбудований прев'ю останніх
//                   повідомлень (lastMessages) + повні повідомлення в messages.
//   messages      — повідомлення обговорення (reference discussionId): необмежена
//                   кількість, тому окрема колекція, а не вбудований масив.
//   hotelRatings  — read-model: агрегований рейтинг готелю (_id = hotelId),
//                   перераховується aggregation pipeline з $merge (див. queries.js).
// =====================================================================

const dbName = "StayHub_Reviews";
const rdb = db.getSiblingDB(dbName);

/** Створити колекцію з валідатором або оновити валідатор існуючої (ідемпотентно). */
function ensureCollection(name, validator) {
  const exists = rdb.getCollectionNames().includes(name);
  if (!exists) {
    rdb.createCollection(name, { validator, validationLevel: "strict", validationAction: "error" });
    print(`created collection ${name}`);
  } else {
    rdb.runCommand({ collMod: name, validator, validationLevel: "strict", validationAction: "error" });
    print(`updated validator for ${name}`);
  }
}

const authorSchema = {
  bsonType: "object",
  required: ["guestId", "displayName"],
  properties: {
    guestId:     { bsonType: ["long", "int"], description: "Guests.Id у StayHub_Booking (посилання без FK)" },
    displayName: { bsonType: "string", minLength: 1, maxLength: 100, description: "копія Guests.FullName (оновлюється подіями)" },
    country:     { bsonType: "string", minLength: 2, maxLength: 2 }
  }
};

// ---------------------------------------------------------------- reviews
ensureCollection("reviews", {
  $jsonSchema: {
    bsonType: "object",
    required: ["hotelId", "hotelName", "author", "rating", "text", "status", "createdAt", "schemaVersion"],
    properties: {
      hotelId:      { bsonType: ["long", "int"], description: "Hotels.Id у StayHub_Catalog (без FK)" },
      hotelName:    { bsonType: "string", minLength: 1, description: "денормалізовано з Каталогу" },
      roomTypeName: { bsonType: "string" },
      bookingId:    { bsonType: ["long", "int"], description: "Bookings.Id у StayHub_Booking — підтверджене проживання" },
      stay: {
        bsonType: "object",
        required: ["checkIn", "checkOut"],
        properties: { checkIn: { bsonType: "date" }, checkOut: { bsonType: "date" }, nights: { bsonType: "int", minimum: 1 } }
      },
      author: authorSchema,
      rating:  { bsonType: "int", minimum: 1, maximum: 5 },
      subRatings: {
        bsonType: "object",
        additionalProperties: { bsonType: "int", minimum: 1, maximum: 5 }
      },
      title:    { bsonType: "string", maxLength: 200 },
      text:     { bsonType: "string", minLength: 1, maxLength: 5000 },
      tripType: { enum: ["business", "couple", "family", "solo", "friends"] },
      photos:   { bsonType: "array", maxItems: 20, items: { bsonType: "string" } },
      comments: {
        bsonType: "array",
        maxItems: 50,
        items: {
          bsonType: "object",
          required: ["author", "text", "createdAt"],
          properties: {
            commentId: { bsonType: "objectId" },
            author:    { bsonType: "string" },
            kind:      { enum: ["guest", "hotelReply", "moderator"] },
            text:      { bsonType: "string", minLength: 1 },
            createdAt: { bsonType: "date" }
          }
        }
      },
      discussionId:  { bsonType: "objectId" },
      helpfulVotes:  { bsonType: "int", minimum: 0 },
      status:        { enum: ["pending", "published", "hidden"] },
      language:      { bsonType: "string" },
      createdAt:     { bsonType: "date" },
      updatedAt:     { bsonType: "date" },
      schemaVersion: { bsonType: "int", minimum: 1 }
    }
  }
});

// ---------------------------------------------------------------- discussions
ensureCollection("discussions", {
  $jsonSchema: {
    bsonType: "object",
    required: ["hotelId", "hotelName", "topic", "createdBy", "messagesCount", "status", "createdAt"],
    properties: {
      hotelId:       { bsonType: ["long", "int"] },
      hotelName:     { bsonType: "string" },
      reviewId:      { bsonType: "objectId", description: "необов'язкове посилання на відгук" },
      topic:         { bsonType: "string", minLength: 3, maxLength: 200 },
      tags:          { bsonType: "array", items: { bsonType: "string" } },
      createdBy:     authorSchema,
      messagesCount: { bsonType: "int", minimum: 0 },
      lastMessages: {
        bsonType: "array",
        maxItems: 3,
        description: "прев'ю останніх 3 повідомлень (вбудовано), повні — у messages",
        items: {
          bsonType: "object",
          required: ["messageId", "author", "text", "createdAt"],
          properties: {
            messageId: { bsonType: "objectId" },
            author:    { bsonType: "string" },
            text:      { bsonType: "string", maxLength: 200 },
            createdAt: { bsonType: "date" }
          }
        }
      },
      status:        { enum: ["open", "closed"] },
      createdAt:     { bsonType: "date" },
      lastActivityAt: { bsonType: "date" }
    }
  }
});

// ---------------------------------------------------------------- messages
ensureCollection("messages", {
  $jsonSchema: {
    bsonType: "object",
    required: ["discussionId", "author", "text", "createdAt"],
    properties: {
      discussionId: { bsonType: "objectId", description: "reference на discussions._id" },
      author:       authorSchema,
      isStaff:      { bsonType: "bool" },
      text:         { bsonType: "string", minLength: 1, maxLength: 4000 },
      replyTo:      { bsonType: "objectId" },
      attachments:  { bsonType: "array", items: { bsonType: "object", required: ["url"], properties: { url: { bsonType: "string" }, type: { bsonType: "string" } } } },
      reactions:    { bsonType: "object" },
      createdAt:    { bsonType: "date" },
      editedAt:     { bsonType: "date" }
    }
  }
});

// ---------------------------------------------------------------- hotelRatings (read model)
ensureCollection("hotelRatings", {
  $jsonSchema: {
    bsonType: "object",
    required: ["_id", "hotelName", "averageRating", "reviewsCount", "distribution", "updatedAt"],
    properties: {
      _id:           { bsonType: ["long", "int"], description: "= hotelId" },
      hotelName:     { bsonType: "string" },
      averageRating: { bsonType: ["double", "decimal", "int"], minimum: 1, maximum: 5 },
      reviewsCount:  { bsonType: "int", minimum: 0 },
      distribution:  { bsonType: "object" },
      subRatingsAvg: { bsonType: "object" },
      updatedAt:     { bsonType: "date" }
    }
  }
});

// =====================================================================
// ІНДЕКСИ — кожен під конкретний запит
// =====================================================================

// «опубліковані відгуки готелю, нові спочатку» (сторінка готелю, пагінація)
rdb.reviews.createIndex({ hotelId: 1, status: 1, createdAt: -1 }, { name: "ix_reviews_hotel_status_created" });
// «відгуки готелю за рейтингом» (фільтр «лише 5★», сортування)
rdb.reviews.createIndex({ hotelId: 1, rating: -1 }, { name: "ix_reviews_hotel_rating" });
// «усі відгуки гостя» + оновлення author.displayName подією GuestUpdated
rdb.reviews.createIndex({ "author.guestId": 1 }, { name: "ix_reviews_author" });
// один відгук на одне бронювання (unique лише для документів, де bookingId є)
rdb.reviews.createIndex(
  { bookingId: 1 },
  { name: "ux_reviews_booking", unique: true, partialFilterExpression: { bookingId: { $exists: true } } }
);
// повнотекстовий пошук по заголовку й тексту.
// language_override перенаправлено на неіснуюче поле: інакше MongoDB бере мову з поля
// "language" документа, а "uk" не підтримується text-індексом.
const txOld = rdb.reviews.getIndexes().find((i) => i.name === "tx_reviews_text");
if (txOld && txOld.language_override !== "textSearchLanguage") rdb.reviews.dropIndex("tx_reviews_text");
rdb.reviews.createIndex(
  { title: "text", text: "text" },
  { name: "tx_reviews_text", default_language: "none", language_override: "textSearchLanguage", weights: { title: 3, text: 1 } }
);
// «відгуки з фото» — розріджений індекс тільки по документах, де поле photos існує
rdb.reviews.createIndex({ photos: 1 }, { name: "ix_reviews_photos", sparse: true });

// «обговорення готелю за останньою активністю»
rdb.discussions.createIndex({ hotelId: 1, lastActivityAt: -1 }, { name: "ix_discussions_hotel_activity" });
// «обговорення за тегом»
rdb.discussions.createIndex({ tags: 1 }, { name: "ix_discussions_tags" });

// «повідомлення гілки в хронологічному порядку» (keyset-пагінація по createdAt)
rdb.messages.createIndex({ discussionId: 1, createdAt: 1 }, { name: "ix_messages_discussion_created" });

// hotelRatings: _id = hotelId — первинного індексу достатньо; «топ готелів за рейтингом»
rdb.hotelRatings.createIndex({ averageRating: -1, reviewsCount: -1 }, { name: "ix_hotelRatings_top" });

print("init.js done:");
printjson(rdb.getCollectionNames().sort());

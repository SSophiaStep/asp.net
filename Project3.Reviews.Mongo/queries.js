// =====================================================================
// Проєкт №3 — StayHub.Reviews (MongoDB)
// Крок 3. Запити перевірки: CRUD, пошук, пагінація, embedding/referencing,
//         гнучка схема, aggregation pipeline. Запускати ПІСЛЯ seed.js.
// Тестові зміни прибираються в кінці (скрипт можна запускати повторно).
//
// Запуск:  mongosh "mongodb://localhost:27017" queries.js
// =====================================================================

const rdb = db.getSiblingDB("StayHub_Reviews");
const title = (t) => print(`\n=== ${t} ===`);

// ---------------------------------------------------------------------
title("1. Гнучка схема: find() повертає документи з різними наборами полів");
rdb.reviews.find({}, { _id: 0, hotelName: 1, rating: 1, status: 1 }).forEach((d) => printjson(d));
rdb.reviews.aggregate([
  { $project: { fields: { $map: { input: { $objectToArray: "$$ROOT" }, as: "f", in: "$$f.k" } } } },
  { $project: { _id: 0, fieldsCount: { $size: "$fields" }, fields: 1 } }
]).forEach((d) => printjson(d));
print("з фото:", rdb.reviews.countDocuments({ photos: { $exists: true } }),
      "| без фото:", rdb.reviews.countDocuments({ photos: { $exists: false } }),
      "| з bookingId:", rdb.reviews.countDocuments({ bookingId: { $exists: true } }));

// ---------------------------------------------------------------------
title("2. Embedding: відгук разом із вбудованими author і comments — одним читанням");
printjson(rdb.reviews.findOne(
  { _id: ObjectId("6750a0000000000000000001") },
  { hotelName: 1, rating: 1, author: 1, comments: 1, stay: 1 }
));

// ---------------------------------------------------------------------
title("3. Referencing: відгук -> обговорення -> повідомлення ($lookup)");
rdb.reviews.aggregate([
  { $match: { discussionId: { $exists: true } } },
  { $lookup: { from: "discussions", localField: "discussionId", foreignField: "_id", as: "discussion" } },
  { $unwind: "$discussion" },
  { $lookup: {
      from: "messages",
      let: { d: "$discussionId" },
      pipeline: [
        { $match: { $expr: { $eq: ["$discussionId", "$$d"] } } },
        { $sort: { createdAt: 1 } },
        { $project: { _id: 0, author: "$author.displayName", text: 1, createdAt: 1 } }
      ],
      as: "messages"
  } },
  { $project: { _id: 0, hotelName: 1, rating: 1, topic: "$discussion.topic", messages: 1 } }
]).forEach((d) => printjson(d));

// ---------------------------------------------------------------------
title("4. Гібрид: прев'ю обговорення без $lookup (вбудовані lastMessages) — сторінка готелю");
rdb.discussions.find(
  { hotelId: 1 },
  { _id: 0, topic: 1, messagesCount: 1, "lastMessages.author": 1, "lastMessages.text": 1 }
).sort({ lastActivityAt: -1 }).forEach((d) => printjson(d));

// ---------------------------------------------------------------------
title("5. Пошук: повнотекстовий ($text) і за вкладеним полем");
rdb.reviews.find(
  { $text: { $search: "сніданок паркінг location" } },
  { _id: 0, hotelName: 1, title: 1, score: { $meta: "textScore" } }
).sort({ score: { $meta: "textScore" } }).forEach((d) => printjson(d));
rdb.reviews.find({ "subRatings.cleanliness": { $gte: 5 } }, { _id: 0, hotelName: 1, subRatings: 1 })
  .forEach((d) => printjson(d));

// ---------------------------------------------------------------------
title("6. Пагінація: skip/limit і keyset (createdAt, _id) — індекс ix_reviews_hotel_status_created");
const pageSize = 1;
print("сторінка 2 (skip/limit):");
rdb.reviews.find({ hotelId: 1, status: "published" }, { _id: 1, rating: 1, createdAt: 1 })
  .sort({ createdAt: -1, _id: -1 }).skip(pageSize * 1).limit(pageSize).forEach((d) => printjson(d));
const first = rdb.reviews.find({ hotelId: 1, status: "published" }).sort({ createdAt: -1, _id: -1 }).limit(1).toArray()[0];
print("наступна сторінка (keyset після першого документа):");
rdb.reviews.find({
  hotelId: 1, status: "published",
  $or: [{ createdAt: { $lt: first.createdAt } }, { createdAt: first.createdAt, _id: { $lt: first._id } }]
}, { _id: 1, rating: 1, createdAt: 1 }).sort({ createdAt: -1, _id: -1 }).limit(pageSize).forEach((d) => printjson(d));

// ---------------------------------------------------------------------
title("7. CRUD: create / read / update (вбудований коментар, лічильник) / delete");
const testId = ObjectId("6750f0000000000000000099");
rdb.reviews.deleteOne({ _id: testId });                                   // на випадок повторного запуску
rdb.reviews.insertOne({
  _id: testId, hotelId: 3, hotelName: "Lviv Old Town Inn",
  author: { guestId: 3, displayName: "Ірина Бондар" },
  rating: 4, text: "Тестовий відгук", status: "pending",
  createdAt: new Date(), schemaVersion: 2
});
printjson(rdb.reviews.findOne({ _id: testId }, { _id: 0, text: 1, status: 1 }));
rdb.reviews.updateOne({ _id: testId }, {
  $set: { status: "published", updatedAt: new Date() },
  $inc: { helpfulVotes: 1 },
  $push: { comments: { $each: [{ commentId: new ObjectId(), author: "Модератор", kind: "moderator", text: "Перевірено", createdAt: new Date() }], $slice: -50 } }
});
printjson(rdb.reviews.findOne({ _id: testId }, { _id: 0, status: 1, helpfulVotes: 1, comments: 1 }));
rdb.reviews.deleteOne({ _id: testId });
print("після видалення:", rdb.reviews.countDocuments({ _id: testId }));

// ---------------------------------------------------------------------
title("8. Валідація схеми: rating = 7 відхиляється");
try {
  rdb.reviews.insertOne({ hotelId: 1, hotelName: "X", author: { guestId: 1, displayName: "X" },
    rating: 7, text: "bad", status: "published", createdAt: new Date(), schemaVersion: 2 });
  print("FAIL: document was inserted");
} catch (e) {
  print("OK: Document failed validation (" + e.code + ")");
}

// ---------------------------------------------------------------------
title("9. Денормалізація: оновлення hotelName подією HotelRenamed з Каталогу (ідемпотентно)");
// Обробник події виконує: updateMany({hotelId}, {$set: {hotelName}}) у reviews, discussions, hotelRatings.
const ev = { hotelId: 3, newName: "Lviv Old Town Inn" };   // та сама назва — нічого не змінює
["reviews", "discussions", "hotelRatings"].forEach((c) => {
  const filter = c === "hotelRatings" ? { _id: ev.hotelId } : { hotelId: ev.hotelId };
  const r = rdb.getCollection(c).updateMany({ ...filter, hotelName: { $ne: ev.newName } }, { $set: { hotelName: ev.newName } });
  print(`${c}: matched ${r.matchedCount}, modified ${r.modifiedCount}`);
});

// ---------------------------------------------------------------------
title("10. Aggregation: середні підоцінки по готелях ($objectToArray + $unwind + $group)");
rdb.reviews.aggregate([
  { $match: { status: "published", subRatings: { $exists: true } } },
  { $project: { hotelName: 1, sr: { $objectToArray: "$subRatings" } } },
  { $unwind: "$sr" },
  { $group: { _id: { hotel: "$hotelName", aspect: "$sr.k" }, avg: { $avg: "$sr.v" } } },
  { $sort: { "_id.hotel": 1, "_id.aspect": 1 } }
]).forEach((d) => printjson(d));

title("11. Aggregation: перерахунок read-model hotelRatings ($group + $merge)");
rdb.reviews.aggregate([
  { $match: { status: "published" } },
  { $group: {
      _id: "$hotelId", hotelName: { $last: "$hotelName" },
      averageRating: { $avg: "$rating" }, reviewsCount: { $sum: 1 },
      r1: { $sum: { $cond: [{ $eq: ["$rating", 1] }, 1, 0] } },
      r2: { $sum: { $cond: [{ $eq: ["$rating", 2] }, 1, 0] } },
      r3: { $sum: { $cond: [{ $eq: ["$rating", 3] }, 1, 0] } },
      r4: { $sum: { $cond: [{ $eq: ["$rating", 4] }, 1, 0] } },
      r5: { $sum: { $cond: [{ $eq: ["$rating", 5] }, 1, 0] } }
  } },
  { $project: { hotelName: 1, averageRating: { $round: ["$averageRating", 2] }, reviewsCount: 1,
                distribution: { "1": "$r1", "2": "$r2", "3": "$r3", "4": "$r4", "5": "$r5" }, updatedAt: "$$NOW" } },
  { $merge: { into: "hotelRatings", on: "_id", whenMatched: "replace", whenNotMatched: "insert" } }
]);
rdb.hotelRatings.find({}, { hotelName: 1, averageRating: 1, reviewsCount: 1, distribution: 1 })
  .sort({ averageRating: -1 }).forEach((d) => printjson(d));
// Ці значення публікуються подією HotelRatingRecalculated -> копія в StayHub_Catalog.Hotels.AverageRating

title("12. Aggregation: найактивніші автори ($facet)");
rdb.reviews.aggregate([
  { $match: { status: "published" } },
  { $facet: {
      byAuthor: [{ $group: { _id: "$author.displayName", reviews: { $sum: 1 }, avgRating: { $avg: "$rating" } } }, { $sort: { reviews: -1 } }],
      byTripType: [{ $group: { _id: { $ifNull: ["$tripType", "unknown"] }, count: { $sum: 1 } } }]
  } }
]).forEach((d) => printjson(d));

title("13. Індекси");
["reviews", "discussions", "messages", "hotelRatings"].forEach((c) =>
  print(c + ": " + rdb.getCollection(c).getIndexes().map((i) => i.name).join(", ")));

title("14. План запиту використовує індекс");
const plan = rdb.reviews.find({ hotelId: 1, status: "published" }).sort({ createdAt: -1 }).explain("queryPlanner");
print(JSON.stringify(plan.queryPlanner.winningPlan).match(/ix_reviews_[a-z_]+/g));

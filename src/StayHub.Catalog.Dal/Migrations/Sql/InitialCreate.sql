IF OBJECT_ID(N'[__EFMigrationsHistory]') IS NULL
BEGIN
    CREATE TABLE [__EFMigrationsHistory] (
        [MigrationId] nvarchar(150) NOT NULL,
        [ProductVersion] nvarchar(32) NOT NULL,
        CONSTRAINT [PK___EFMigrationsHistory] PRIMARY KEY ([MigrationId])
    );
END;
GO

BEGIN TRANSACTION;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261202004331_InitialCreate'
)
BEGIN
    CREATE TABLE [Amenities] (
        [Id] int NOT NULL,
        [Code] varchar(40) NOT NULL,
        [Name] nvarchar(100) NOT NULL,
        [Category] nvarchar(30) NOT NULL,
        CONSTRAINT [PK_Amenities] PRIMARY KEY ([Id]),
        CONSTRAINT [CK_Amenities_Category] CHECK ([Category] IN ('Room', 'Bathroom', 'Tech', 'Food', 'Wellness'))
    );
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261202004331_InitialCreate'
)
BEGIN
    CREATE TABLE [Hotels] (
        [Id] int NOT NULL IDENTITY,
        [Name] nvarchar(200) NOT NULL,
        [Slug] varchar(200) NOT NULL,
        [City] nvarchar(100) NOT NULL,
        [Address] nvarchar(300) NOT NULL,
        [StarRating] tinyint NOT NULL,
        [AverageRating] decimal(3,2) NULL,
        [ReviewsCount] int NOT NULL DEFAULT 0,
        [IsPublished] bit NOT NULL,
        [CreatedAt] datetime2(3) NOT NULL DEFAULT (SYSUTCDATETIME()),
        [UpdatedAt] datetime2(3) NULL,
        [RowVersion] rowversion NOT NULL,
        CONSTRAINT [PK_Hotels] PRIMARY KEY ([Id]),
        CONSTRAINT [CK_Hotels_AvgRating] CHECK ([AverageRating] IS NULL OR [AverageRating] BETWEEN 1 AND 5),
        CONSTRAINT [CK_Hotels_ReviewsCount] CHECK ([ReviewsCount] >= 0),
        CONSTRAINT [CK_Hotels_StarRating] CHECK ([StarRating] BETWEEN 1 AND 5)
    );
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261202004331_InitialCreate'
)
BEGIN
    CREATE TABLE [HotelDetails] (
        [HotelId] int NOT NULL,
        [Description] nvarchar(4000) NULL,
        [CheckInTime] time(0) NOT NULL,
        [CheckOutTime] time(0) NOT NULL,
        [Phone] nvarchar(30) NULL,
        [Email] nvarchar(256) NULL,
        [Latitude] decimal(9,6) NULL,
        [Longitude] decimal(9,6) NULL,
        CONSTRAINT [PK_HotelDetails] PRIMARY KEY ([HotelId]),
        CONSTRAINT [CK_HotelDetails_Lat] CHECK ([Latitude] IS NULL OR [Latitude] BETWEEN -90 AND 90),
        CONSTRAINT [CK_HotelDetails_Lon] CHECK ([Longitude] IS NULL OR [Longitude] BETWEEN -180 AND 180),
        CONSTRAINT [FK_HotelDetails_Hotels_HotelId] FOREIGN KEY ([HotelId]) REFERENCES [Hotels] ([Id]) ON DELETE CASCADE
    );
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261202004331_InitialCreate'
)
BEGIN
    CREATE TABLE [RoomTypes] (
        [Id] int NOT NULL IDENTITY,
        [HotelId] int NOT NULL,
        [Name] nvarchar(100) NOT NULL,
        [Capacity] tinyint NOT NULL,
        [BasePrice] decimal(18,2) NOT NULL,
        [AreaSqm] decimal(6,1) NULL,
        [BedType] nvarchar(30) NOT NULL DEFAULT N'Double',
        [CreatedAt] datetime2(3) NOT NULL DEFAULT (SYSUTCDATETIME()),
        [UpdatedAt] datetime2(3) NULL,
        [RowVersion] rowversion NOT NULL,
        CONSTRAINT [PK_RoomTypes] PRIMARY KEY ([Id]),
        CONSTRAINT [CK_RoomTypes_Area] CHECK ([AreaSqm] IS NULL OR [AreaSqm] > 0),
        CONSTRAINT [CK_RoomTypes_BedType] CHECK ([BedType] IN ('Single', 'Double', 'Twin', 'King', 'Bunk')),
        CONSTRAINT [CK_RoomTypes_Capacity] CHECK ([Capacity] BETWEEN 1 AND 10),
        CONSTRAINT [CK_RoomTypes_Price] CHECK ([BasePrice] > 0),
        CONSTRAINT [FK_RoomTypes_Hotels_HotelId] FOREIGN KEY ([HotelId]) REFERENCES [Hotels] ([Id]) ON DELETE NO ACTION
    );
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261202004331_InitialCreate'
)
BEGIN
    CREATE TABLE [Rooms] (
        [Id] int NOT NULL IDENTITY,
        [RoomTypeId] int NOT NULL,
        [RoomNumber] nvarchar(10) NOT NULL,
        [Floor] smallint NOT NULL,
        [IsActive] bit NOT NULL,
        [CreatedAt] datetime2(3) NOT NULL DEFAULT (SYSUTCDATETIME()),
        CONSTRAINT [PK_Rooms] PRIMARY KEY ([Id]),
        CONSTRAINT [CK_Rooms_Floor] CHECK ([Floor] BETWEEN -2 AND 200),
        CONSTRAINT [FK_Rooms_RoomTypes_RoomTypeId] FOREIGN KEY ([RoomTypeId]) REFERENCES [RoomTypes] ([Id]) ON DELETE NO ACTION
    );
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261202004331_InitialCreate'
)
BEGIN
    CREATE TABLE [RoomTypeAmenities] (
        [RoomTypeId] int NOT NULL,
        [AmenityId] int NOT NULL,
        [AddedAt] datetime2(3) NOT NULL DEFAULT (SYSUTCDATETIME()),
        [IsComplimentary] bit NOT NULL,
        [ExtraCharge] decimal(18,2) NULL,
        CONSTRAINT [PK_RoomTypeAmenities] PRIMARY KEY ([RoomTypeId], [AmenityId]),
        CONSTRAINT [CK_RoomTypeAmenities_Charge] CHECK (([IsComplimentary] = 1 AND [ExtraCharge] IS NULL) OR ([IsComplimentary] = 0 AND [ExtraCharge] > 0)),
        CONSTRAINT [FK_RoomTypeAmenities_Amenities_AmenityId] FOREIGN KEY ([AmenityId]) REFERENCES [Amenities] ([Id]) ON DELETE CASCADE,
        CONSTRAINT [FK_RoomTypeAmenities_RoomTypes_RoomTypeId] FOREIGN KEY ([RoomTypeId]) REFERENCES [RoomTypes] ([Id]) ON DELETE CASCADE
    );
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261202004331_InitialCreate'
)
BEGIN
    IF EXISTS (SELECT * FROM [sys].[identity_columns] WHERE [name] IN (N'Id', N'Category', N'Code', N'Name') AND [object_id] = OBJECT_ID(N'[Amenities]'))
        SET IDENTITY_INSERT [Amenities] ON;
    EXEC(N'INSERT INTO [Amenities] ([Id], [Category], [Code], [Name])
    VALUES (1, N''Tech'', ''wifi'', N''Wi-Fi''),
    (2, N''Room'', ''air-cond'', N''Кондиціонер''),
    (3, N''Food'', ''minibar'', N''Мінібар''),
    (4, N''Food'', ''breakfast'', N''Сніданок''),
    (5, N''Bathroom'', ''bathtub'', N''Ванна''),
    (6, N''Wellness'', ''sauna'', N''Сауна''),
    (7, N''Tech'', ''smart-tv'', N''Smart TV''),
    (8, N''Room'', ''balcony'', N''Балкон'')');
    IF EXISTS (SELECT * FROM [sys].[identity_columns] WHERE [name] IN (N'Id', N'Category', N'Code', N'Name') AND [object_id] = OBJECT_ID(N'[Amenities]'))
        SET IDENTITY_INSERT [Amenities] OFF;
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261202004331_InitialCreate'
)
BEGIN
    CREATE UNIQUE INDEX [IX_Amenities_Code] ON [Amenities] ([Code]);
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261202004331_InitialCreate'
)
BEGIN
    CREATE INDEX [IX_Hotels_City_Stars] ON [Hotels] ([City], [StarRating]);
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261202004331_InitialCreate'
)
BEGIN
    CREATE INDEX [IX_Hotels_Name] ON [Hotels] ([Name]);
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261202004331_InitialCreate'
)
BEGIN
    CREATE UNIQUE INDEX [IX_Hotels_Slug] ON [Hotels] ([Slug]);
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261202004331_InitialCreate'
)
BEGIN
    EXEC(N'CREATE INDEX [IX_Rooms_Active] ON [Rooms] ([IsActive]) WHERE [IsActive] = 1');
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261202004331_InitialCreate'
)
BEGIN
    CREATE UNIQUE INDEX [IX_Rooms_RoomTypeId_RoomNumber] ON [Rooms] ([RoomTypeId], [RoomNumber]);
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261202004331_InitialCreate'
)
BEGIN
    CREATE INDEX [IX_RoomTypeAmenities_Amenity_AddedAt] ON [RoomTypeAmenities] ([AmenityId], [AddedAt]);
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261202004331_InitialCreate'
)
BEGIN
    CREATE UNIQUE INDEX [IX_RoomTypes_HotelId_Name] ON [RoomTypes] ([HotelId], [Name]);
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261202004331_InitialCreate'
)
BEGIN
    CREATE INDEX [IX_RoomTypes_Price_Capacity] ON [RoomTypes] ([BasePrice], [Capacity]);
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261202004331_InitialCreate'
)
BEGIN
    INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
    VALUES (N'20261202004331_InitialCreate', N'8.0.11');
END;
GO

COMMIT;
GO


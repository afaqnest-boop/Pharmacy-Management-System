// Krypton palettes share cached GDI+ bitmaps (e.g. check-box glyphs) across threads; UI tests on parallel STA threads
// would lock the same bitmap at once ("Bitmap region is already locked").
[assembly: CollectionBehavior(DisableTestParallelization = true)]

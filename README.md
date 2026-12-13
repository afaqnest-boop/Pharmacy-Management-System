# نظام إدارة الصيدلية

## تشغيل قاعدة البيانات التجريبية

الأمر المعتمد (مسار `pharmacy-demo.db` يُحل داخل التطبيق — تجنّب تمرير المسار يدوياً إن احتوى مسافات):

```bash
dotnet run --project src/Pharmacy.Desktop -- --demo
```

بذر/تحديث بيانات تجريبية (لا يلمس `pharmacy.db` الحي):

```bash
dotnet run --project tools/Pharmacy.DemoSeed
```

دخول: `admin` / `1234`

> ملاحظة: `--db <path>` ما زال مدعوماً لمسارات مخصصة؛ للتجربة استخدم دائماً `--demo`.

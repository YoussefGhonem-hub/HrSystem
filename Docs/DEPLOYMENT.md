# الـ Deployment (P13)

الملف ده لصاحب المشروع أو أي حد بيرفع نسخة جديدة على السيرفر. الـ secrets نفسها في [SECRETS.md](SECRETS.md).

## قبل أول deploy بعد P13 (مرة واحدة)

| Variable | ليه | من غيره |
|---|---|---|
| `Cors__AllowedOrigins__0` | عنوان الويب، مثلاً `https://hr.example.com`. لو في أكتر من عنوان: `__1` و `__2`، أو قيمة واحدة مفصولة بـ comma. | **الـ API مش هيقوم**، والـ log فيه اسم الإعداد الناقص. |
| `ASPNETCORE_ENVIRONMENT` | `Production` أو `Staging`. | لو مش متحط، بيبقى Production. |
| `Firebase__CredentialsJson` أو `Firebase__CredentialsPath` | الـ push للموبايل (P12). | الـ push مقفول، والإشعارات جوه التطبيق شغالة عادي. |

- **الـ JWT issuer اتغيّر** (`HrSystem.Api` / `HrSystem.Clients`). أول ما النسخة دي تشتغل، كل الناس هتعمل login تاني مرة واحدة. ده متوقع.
- **Swagger** مقفول في Production. لو محتاجه مؤقتاً: `Swagger__Enabled=true`. وفي Staging شغال لوحده.

## النشر من GitHub (الطريقة المقترحة)

الـ workflow اسمه **Deploy backend (SmarterASP)** (`.github/workflows/deploy-backend.yml`):
- بيشتغل بالزرار بس (Actions ← Deploy backend ← Run workflow)، ومفيش أي تشغيل على push.
- بينشر من `dev` بس، ولازم تكتب `DEPLOY` في خانة التأكيد.
- بيشغّل نفس الـ tests بتاعة الـ CI الأول، ولو فشلت مابينشرش.
- بياخد القيم من الـ GitHub Secrets ويكتب `appsettings.Production.json` جوه النسخة بس (الأسماء في [SECRETS.md](SECRETS.md)).
- بيرفع `app_offline.htm` الأول، وبعدين الملفات (FTPS)، وبعدين بيشيله.
- بعد النشر: `/health` لازم يرجّع 200، و`appsettings.Production.json` و`appsettings.json` و`web.config` لازم مايتفتحوش من الـ browser، وإلا الـ workflow بيفشل.
- **مابيشغّلش migrations** ومابيلمسش الداتابيز.

### الترتيب كل مرة

1. **Backup للداتابيز** (تحت في "الـ Backup والـ Restore"). نزّل الملف واحفظه برة السيرفر.
2. **الـ migrations بالإيد**، من جهازك:
   ```powershell
   git switch dev; git pull
   ./tools/deploy/build-release.ps1 -Output E:\release\<التاريخ>
   E:\release\<التاريخ>\efbundle.exe --connection "<connection string بتاع السيرفر>"
   ```
   - لو الـ connection string مش عايزه يظهر في الـ history بتاع PowerShell: حطه في `$env:HR_CS` بـ `Read-Host -MaskInput` واستخدم `--connection $env:HR_CS`.
   - لو فشل: ماتنشرش. الداتابيز لسه على النسخة القديمة والـ API القديم شغال.
   - الـ migrations اللي مستنية دلوقتي على السيرفر التجريبي: `M7_*` و`M8_PunchIdempotencyKey` و`D13_DeductLateness` و`ATT09_EmployeeAttendancePolicy` (ده بيحوّل قيم الحضور القديمة لكل موظف لـ policy **مش مفعّلة**، وبيمسح سطور الإعدادات القديمة).
3. **اضغط Run workflow** على `dev`، واكتب `DEPLOY`.
4. **اتأكد** من آخر خطوة في الـ run: `health: Healthy` (أو `Degraded` مع storage لو مفاتيح AWS مش متحطة).

> أول نشر بالـ workflow هيكتب `web.config` جديد فوق اللي على السيرفر. أي environment variables كانت متحطة فيه هتروح، والقيم بقت جاية من الـ secrets. لو في قيمة على السيرفر مش في الجدول، ضيفها الأول.

## كل deploy (بالإيد، من غير GitHub)

1. **اعمل النسخة:**
   ```powershell
   ./tools/deploy/build-release.ps1 -Output E:\release\<التاريخ>
   ```
   بيشغّل الـ unit tests، وبيعمل publish للـ API في `app\`، وبيعمل `efbundle.exe` فيه الـ migrations كلها.
2. **خد backup من الداتابيز** (تحت).
3. **طبّق الـ migrations** قبل ما النسخة الجديدة تشتغل:
   ```powershell
   E:\release\<التاريخ>\efbundle.exe --connection "<connection string بتاع السيرفر>"
   ```
   - بيطبّق اللي ناقص بس. تشغيله تاني مش بيعمل حاجة.
   - لو فشل، ماتكمّلش. الداتابيز لسه على النسخة القديمة، والـ API القديم شغال عليها.
4. **انسخ `app\`** على السيرفر، فوق القديم. الـ `web.config` اللي على السيرفر فيه الـ environment variables، فماتمسحوش.
5. **اتأكد:** `GET https://<api>/health`:
   ```json
   {"status":"Healthy","checks":{"database":{"status":"Healthy"},"storage":{"status":"Healthy"}}}
   ```
   - `Degraded` مع `storage`: مفاتيح AWS مش متحطة، فالرفع مش هيشتغل والباقي شغال.
   - `Unhealthy`: السيرفر مش شايف الداتابيز أو الـ S3.

### لو نسيت الخطوة 3

الـ API **مش هيقوم**، وفي الـ log هتلاقي:
`The database has N pending migration(s) (...). Apply them with the migration bundle ...`

ده مقصود، عشان السيرفر مايشتغلش على schema قديمة. شغّل الـ bundle وبعدين اعمل restart.

ولو محتاج ترجع للطريقة القديمة مؤقتاً (الـ API يطبّق الـ migrations وهو بيقوم): `Database__MigrateOnStartup=true`.

## الـ Backup والـ Restore

**الـ Backup** (قبل كل deploy، وكل يوم من الـ hosting لو بيدعم):

```sql
BACKUP DATABASE [HrSystem] TO DISK = N'D:\backup\HrSystem-2027-01-01.bak' WITH INIT, CHECKSUM;
RESTORE VERIFYONLY FROM DISK = N'D:\backup\HrSystem-2027-01-01.bak' WITH CHECKSUM;
```

على site4now: من الـ control panel (MSSQL → Backup). نزّل الملف واحفظه برة السيرفر.

**الـ Restore** (في داتابيز جديدة الأول، عشان تتأكد قبل ما تبدّل):

```sql
RESTORE FILELISTONLY FROM DISK = N'D:\backup\HrSystem-2027-01-01.bak';   -- أسماء الملفات
RESTORE DATABASE [HrSystem_restore] FROM DISK = N'D:\backup\HrSystem-2027-01-01.bak'
  WITH MOVE N'<data name>' TO N'D:\data\HrSystem_restore.mdf',
       MOVE N'<log name>'  TO N'D:\data\HrSystem_restore_log.ldf', CHECKSUM;
DBCC CHECKDB ([HrSystem_restore]) WITH NO_INFOMSGS;
```

**الـ Drill** (2027-01-01، على LocalDB):
- `efbundle.exe` على داتابيز فاضية طبّق الـ 42 migration، وتشغيله تاني ماعملش حاجة.
- backup بـ CHECKSUM، و VERIFYONLY سليم، و restore في داتابيز تانية.
- النسختين نفس العدد: 42 migration، و 92 table، و 247 index.
- `DBCC CHECKDB` نضيف.

الـ drill على السيرفر الحقيقي لسه على صاحب المشروع، لأنه محتاج صلاحيات الـ hosting.

## الـ Logs

على السيرفر الـ logs سطر JSON لكل entry، وفيه `CorrelationId` و `UserId` و `TenantId`:

- كل response فيه header اسمه `X-Correlation-ID`. لو حد بلّغ عن مشكلة، خد الرقم ده ودوّر بيه في الـ logs.
- الموبايل أو الويب يقدروا يبعتوا `X-Correlation-ID` بتاعهم، والسيرفر بيرجّعه زي ما هو لو كان حروف وأرقام بس، لحد 64 حرف.
- `Logging__Json=false` بيرجّع الشكل العادي.

## الـ Rate limits

كل الأرقام في الدقيقة، وكلها بتتغيّر من الـ environment:

| Variable | الافتراضي | على إيه |
|---|---|---|
| `RateLimiting__AuthPermitPerMinute` | 60 | الـ login وتغيير الباسورد، لكل IP |
| `RateLimiting__UploadPermitPerMinute` | 30 | أي رفع ملف، لكل مستخدم (أو IP قبل الـ login) |
| `RateLimiting__GeneralPermitPerMinute` | 1200 | كل الـ requests، لكل مستخدم (أو IP قبل الـ login). `/health` مش محسوب |
| `RateLimiting__DevicePermitPerMinute` | 600 | أجهزة البصمة، لكل IP |

فوق الحد السيرفر بيرد بـ 429.

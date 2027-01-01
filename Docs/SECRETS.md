# الـ Secrets (SEC-01)

من 2026-12-30، مفيش أي secret في `appsettings.json`.

**الـ API بيقف وهو بيقوم** لو إعداد أساسي ناقص (`RequiredSettings`)، ورسالته فيها أسماء الإعدادات والـ variables اللي تتحط، من غير أي قيمة:
- في كل مكان: `ConnectionStrings:DefaultConnection`، و`JwtSettings:Key` (32 byte على الأقل)، و`JwtSettings:Issuer`، و`JwtSettings:Audience`.
- على السيرفر (مش Development ولا Testing) كمان: `Cors:AllowedOrigins`.
- مفاتيح AWS مش بتوقف التشغيل: من غيرها الرفع والصور والمستندات بس اللي بتقف، والـ API بيكتب warning بأسماء الناقص.

## النشر من GitHub (deploy-backend.yml)

الـ workflow بيكتب وقت النشر ملف `appsettings.Production.json` من الـ GitHub Secrets، جوه النسخة اللي بتترفع بس. الملف ده في `.gitignore`، ومش بيطلع في الـ logs، ومش بيترفع كـ artifact، والـ `web.config` بيمنع الـ browser يفتحه (والـ workflow بيتأكد إنه بيرجع 404 بعد النشر).

الـ secrets بتتضاف بالسكريبت [tools/deploy/set-github-secrets.ps1](../tools/deploy/set-github-secrets.ps1) (صاحب المشروع بيشغّله):

```powershell
pwsh -File .\tools\deploy\set-github-secrets.ps1 -SettingsFile 'D:\private\hr-settings.json'
```

### الـ Secrets

| الاسم | بيعمل إيه | تجيبه منين | لازم؟ |
|---|---|---|---|
| `PROD_DB_CONNECTION` | connection string الداتابيز (`ConnectionStrings:DefaultConnection`) | control panel بتاع SmarterASP ← Databases ← MSSQL ← الداتابيز ← Connection string | أيوه |
| `PROD_JWT_KEY` | مفتاح توقيع الـ tokens (`JwtSettings:Key`) | السكريبت بيولّد واحد جديد كل مرة. كل الناس هتعمل login تاني مرة واحدة | أيوه |
| `PROD_AWS_ACCESS_KEY` | رفع الملفات على S3 (`AWSConfiguration:AWSAccessKey`) | AWS console ← IAM ← Users ← الـ user بتاع S3 ← Security credentials ← Access keys | لأ، بس من غيره الرفع والصور والمستندات بتقف |
| `PROD_AWS_SECRET_KEY` | الجزء السري من مفتاح S3 (`AWSConfiguration:AWSSecretKey`) | بيظهر مرة واحدة لما المفتاح اتعمل. لو ضاع لازم مفتاح جديد | زي اللي فوقه |
| `PROD_FIREBASE_CREDENTIALS_JSON` | إشعارات الموبايل (`Firebase:CredentialsJson`) | Firebase console ← Project settings ← Service accounts ← Generate new private key (ملف json) | لأ، من غيره الـ push مقفول |
| `FTP_USERNAME` | رفع النسخة على السيرفر | control panel بتاع SmarterASP ← FTP: الحساب اللي يقدر يكتب في فولدر الـ API | أيوه |
| `FTP_PASSWORD` | باسورد حساب الـ FTP ده | نفس الصفحة (لو محدش عارفه اعمله reset هناك) | أيوه |

### الـ Variables (مش سرية)

| الاسم | بيعمل إيه | القيمة |
|---|---|---|
| `PROD_API_BASE_URL` | عنوان الـ API من غير `/api`، للـ health check بعد النشر | متحط |
| `FTP_SERVER` | الـ host بتاع الـ FTP | متحط |
| `PROD_CORS_ORIGINS` | عنوان (أو عناوين مفصولة بـ comma) الويب اللي الناس بتفتحه | السكريبت بيسأل عنه |
| `FTP_API_DIR` | فولدر موقع الـ API على الـ FTP | السكريبت بيسأل عنه |
| `FTP_PROTOCOL` | `ftps` (الافتراضي) أو `ftp` لو السيرفر مش بيقبل TLS | اختياري |
| `PROD_AWS_BUCKET`، `PROD_AWS_REGION`، `MOBILE_ANDROID_STORE_URL`، `MOBILE_IOS_STORE_URL` | بيغيّروا القيم اللي في `appsettings.json` | اختياري |

## الـ Production بالإيد (من غير GitHub)

حط القيم دي على السيرفر كـ environment variables **قبل** الـ deploy. من غيرها الـ API مش هيقوم.

| Variable | القيمة |
|---|---|
| `ConnectionStrings__DefaultConnection` | connection string الـ database (بعد تغيير الباسورد) |
| `JwtSettings__Key` | مفتاح عشوائي، 32 byte على الأقل (الطريقة تحت) |
| `AWSConfiguration__AWSAccessKey` | الـ access key الجديد من AWS IAM |
| `AWSConfiguration__AWSSecretKey` | الـ secret key الجديد |

وبعد P13 لازم كمان `Cors__AllowedOrigins__0` (عنوان الويب). التفاصيل وخطوات كل deploy في [DEPLOYMENT.md](DEPLOYMENT.md).

على IIS (site4now): من الـ control panel لو بيدعم environment variables، أو في `web.config` اللي الـ publish بيطلّعه:

```xml
<aspNetCore processPath="dotnet" arguments=".\HrSystem.API.dll" hostingModel="inprocess">
  <environmentVariables>
    <environmentVariable name="ASPNETCORE_ENVIRONMENT" value="Production" />
    <environmentVariable name="ConnectionStrings__DefaultConnection" value="..." />
    <environmentVariable name="JwtSettings__Key" value="..." />
    <environmentVariable name="AWSConfiguration__AWSAccessKey" value="..." />
    <environmentVariable name="AWSConfiguration__AWSSecretKey" value="..." />
  </environmentVariables>
</aspNetCore>
```

`web.config` ده بيفضل على السيرفر بس، ومينفعش يدخل الريبو.

## الـ Rotation (صاحب المشروع)

القيم القديمة لسه موجودة في الـ git history، فاعتبرها **محروقة** وغيّرها كلها:

1. **باسورد الـ database:** غيّره من control panel الـ hosting، وحط الـ connection string الجديد في `ConnectionStrings__DefaultConnection`.
2. **مفتاح الـ JWT:** اعمل واحد جديد. كل الـ users هيعملوا login تاني، والتوكنات القديمة مش هتشتغل.
   ```powershell
   [Convert]::ToBase64String([Security.Cryptography.RandomNumberGenerator]::GetBytes(64))
   ```
3. **AWS:** من IAM اعمل access key جديد للـ user، وحطه في الـ variables، وبعدين **deactivate** للقديم وامسحه. وراجع CloudTrail لأي استخدام غريب للمفتاح القديم.
4. **الـ git history (اختياري):** `git filter-repo` يمسح الملف القديم من الـ history، بس محتاج force push وكل اللي عندهم clone يعملوا clone من جديد. بعد الـ rotation القيم القديمة ملهاش لازمة، فده قرار صاحب المشروع.

## الـ Development

- الـ API في Development بيشتغل على LocalDB (`HrSystem_Dev`)، والإعداد في `appsettings.Development.json`. قبل كده كان بياخد connection string الـ production، فأي تشغيل local بالـ demo seed كان بيكتب داتا وهمية في الـ production.
- لو محتاج database تانية أو مفاتيح AWS للرفع:
  ```bash
  cd HrSystem.API
  dotnet user-secrets set "ConnectionStrings:DefaultConnection" "..."
  dotnet user-secrets set "AWSConfiguration:AWSAccessKey" "..."
  dotnet user-secrets set "AWSConfiguration:AWSSecretKey" "..."
  ```
- الـ tests بتستخدم مفتاح JWT خاص بيها وdatabases اسمها `hrtest_*` بس.

## CI

الـ job اللي اسمه `secrets-scan` بيشغّل `gitleaks` على الملفات الحالية، ولو لقى secret بيفشل.

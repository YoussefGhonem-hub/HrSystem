# الـ Secrets (SEC-01)

من 2026-12-30، مفيش أي secret في `appsettings.json`. الـ API بيرفض يشتغل لو connection string الـ database أو مفتاح الـ JWT مش متظبطين، وبيقول اسم الـ variable الناقص.

## الـ Production: قبل أول deploy من الـ branch ده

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

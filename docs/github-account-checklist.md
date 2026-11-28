# Maintainer checklist: the GitHub account and signed releases

Kairos updates itself from this repository's releases, so whoever controls the account controls every user's next update.
Part A protects the account now. Part B comes with the first signed release.

## Part A: the account (any time)

1. **Settings → Password and authentication:** add a passkey or a hardware security key as the main second factor, remove SMS as a fallback, and keep the recovery codes offline.
2. **Settings → Sessions** and **Settings → Applications** (OAuth apps, GitHub apps): sign out of and revoke everything you do not use.
3. **Settings → Developer settings → Personal access tokens:** delete the classic tokens. If one is needed, make a fine-grained token for `BasilForge/Kairos` only, expiring in 30 days or less.
4. **Repository → Settings → General → Releases:** turn on **Enable release immutability**. From then on: create each release as a draft, upload every file, check it, then publish. A published release cannot change; a fix is a new version.
5. **Repository → Settings → Rules → Rulesets → New tag ruleset** for `v*`: restrict creations, updates and deletions, with the repository admin as the only bypass. Optional: a branch ruleset for `master` that blocks force pushes and deletions (admin bypass).
6. **Repository → Settings → Code security:** private vulnerability reporting (SECURITY.md relies on it), Dependabot alerts, and secret scanning with push protection.
7. **Repository → Settings → Actions → General** (once the workflows are pushed): allow only `actions/*` and `signpath/*`; workflow permissions "Read repository contents"; Actions may not create pull requests. **Settings → Environments:** create `release` with yourself as the required reviewer (the release workflow waits for you).
8. **SignPath** (after SignPath Foundation accepts the project): its own second factor, and yourself as the only approver.

Signing setup for `.github/workflows/release.yml`, once SignPath accepts the project: install SignPath's GitHub app, create the project `kairos`, the signing policy `release-signing` and an artifact configuration from `tools/ci/signpath/any-pe.xml`; then add the secret `SIGNPATH_API_TOKEN` and the variables `SIGNPATH_ORGANIZATION_ID`, `SIGNPATH_PROJECT_SLUG`, `SIGNPATH_POLICY_SLUG` and `SIGNPATH_ARTIFACT_CONFIG`. In the application, ask whether they also sign Velopack's `Update.exe`, its stub and Setup, and the bundled Visual C++ runtime installer.

The limit: these steps stop a stolen password or token from changing published releases. They cannot stop someone who holds the whole account from publishing a new one. Only signed releases plus Part B close that.

## Part B: the first signed release

1. Run **Actions → Release build** with SignPath set up, approve the `release` environment, and approve each of the three signing requests in SignPath (Kairos's files, Velopack's Setup, the install wizard).
2. The same release carries Kairos's own check: before an update goes in, Kairos checks that the new version is signed by the same publisher as the running one. It protects users from the second signed release on, so it must ship in the first one.
3. Before publishing, try an update between two signed test builds through the local update folder (it restarts Kairos).
4. Only then do the README and SECURITY.md say that Kairos is signed.

---

## قائمة المشرف: حساب GitHub والإصدارات الموقَّعة

يحدّث كايروس نفسه من إصدارات هذا المستودع، فمن يملك الحساب يملك التحديث القادم لكل مستخدم.
يحمي الجزء الأول الحساب من الآن، ويأتي الجزء الثاني مع أول إصدار موقَّع.

### الجزء الأول: الحساب (في أي وقت)

1. من **Settings → Password and authentication**: أضف مفتاح مرور (passkey) أو مفتاح أمان عتاديًا عاملًا ثانيًا رئيسًا، واحذف الرسائل النصية بديلًا، واحفظ رموز الاسترداد بعيدًا عن الإنترنت.
2. من **Settings → Sessions** و**Settings → Applications** (تطبيقات OAuth وتطبيقات GitHub): سجّل الخروج من كل ما لا تستخدمه وألغِ صلاحيته.
3. من **Settings → Developer settings → Personal access tokens**: احذف الرموز الكلاسيكية. وإن احتجت إلى رمز، فأنشئ رمزًا دقيق الصلاحيات للمستودع `BasilForge/Kairos` وحده، تنتهي صلاحيته خلال 30 يومًا أو أقل.
4. من **Repository → Settings → General → Releases**: فعّل **Enable release immutability**. ومن بعدها: أنشئ كل إصدار مسودةً، وارفع ملفاته كلها، وراجعه، ثم انشره. لا يتغير الإصدار المنشور، وأي إصلاح يكون إصدارًا جديدًا.
5. من **Repository → Settings → Rules → Rulesets → New tag ruleset** للوسوم `v*`: امنع الإنشاء والتعديل والحذف، واجعل مدير المستودع وحده مستثنًى. واختياريًا: قاعدة للفرع `master` تمنع الدفع القسري والحذف (مع استثناء المدير).
6. من **Repository → Settings → Code security**: فعّل الإبلاغ الخاص عن الثغرات (يعتمد عليه SECURITY.md)، وتنبيهات Dependabot، وفحص الأسرار مع حماية الدفع.
7. من **Repository → Settings → Actions → General** (بعد رفع ملفات سير العمل): اسمح بـ `actions/*` و`signpath/*` فقط، واجعل صلاحيات سير العمل «قراءة محتوى المستودع»، وامنع Actions من إنشاء طلبات الدمج. ومن **Settings → Environments**: أنشئ البيئة `release` واجعل نفسك المراجع المطلوب (ينتظر سير عمل الإصدار موافقتك).
8. في **SignPath** (بعد قبول SignPath Foundation للمشروع): فعّل العامل الثاني الخاص به، واجعل نفسك المعتمِد الوحيد.

إعداد التوقيع لملف `.github/workflows/release.yml` بعد قبول SignPath للمشروع: ثبّت تطبيق SignPath على GitHub، وأنشئ المشروع `kairos` وسياسة التوقيع `release-signing` وإعداد الملفات من `tools/ci/signpath/any-pe.xml`؛ ثم أضف السر `SIGNPATH_API_TOKEN` والمتغيرات `SIGNPATH_ORGANIZATION_ID` و`SIGNPATH_PROJECT_SLUG` و`SIGNPATH_POLICY_SLUG` و`SIGNPATH_ARTIFACT_CONFIG`. واسألهم في طلب الانضمام: هل يوقّعون أيضًا ملفات Velopack (`Update.exe` وملف التشغيل ومثبّته) ومثبّت Visual C++ المرفق؟

حدود هذه الخطوات: تمنع كلمة مرور أو رمزًا مسروقًا من تغيير الإصدارات المنشورة، لكنها لا تمنع من يملك الحساب كله من نشر إصدار جديد. ولا يسد ذلك إلا الإصدارات الموقَّعة مع الجزء الثاني.

### الجزء الثاني: أول إصدار موقَّع

1. شغّل **Actions → Release build** بعد إعداد SignPath، ووافق على البيئة `release`، ثم وافق على طلبات التوقيع الثلاثة في SignPath (ملفات كايروس، ومثبّت Velopack، ومعالج التثبيت).
2. يحمل الإصدار نفسه فحص كايروس الخاص: قبل تثبيت أي تحديث، يتحقق كايروس من أن الإصدار الجديد موقَّع من ناشر الإصدار العامل نفسه. وهو يحمي المستخدمين ابتداءً من الإصدار الموقَّع الثاني، لذا يجب أن يصل مع الأول.
3. قبل النشر، جرّب التحديث بين نسختين تجريبيتين موقَّعتين عبر مجلد التحديث المحلي (يعيد تشغيل كايروس).
4. وبعد ذلك فقط يذكر README وSECURITY.md أن كايروس موقَّع.

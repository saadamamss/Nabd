-- 0031__platform_usage_grants.sql — P5 spec 09 (FR-60, plan/02 §5)
-- لوحة المنصّة تعدّ الأسطول على المسار المُدقَّق (nabd_admin BYPASSRLS):
-- الأصول النشطة والأجهزة التي ما زال اعتمادها حيًّا. منحة الجدول بلا USAGE
-- على المخطط تفشل عند أول استعلام (درس 0029) — الاثنتان هنا، ولا شيء غيرهما.
-- لا منح لـnabd_app: هذه قراءة منصّة، لا قراءة مستأجر (نفس قانون الـcaggs).
BEGIN;

GRANT USAGE ON SCHEMA assets TO nabd_admin;
GRANT SELECT ON assets.assets, assets.devices TO nabd_admin;

COMMIT;

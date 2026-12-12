# خطة التنفيذ - نظام إدارة المركز التعليمي

## Phase 0 — توثيق المتطلبات ✅
- [x] Scope Definition
- [x] قائمة الشاشات
- [x] قائمة التقارير

## Phase 1 — الأساس التقني ✅
- [x] مراجعة DB Schema
- [x] Validation Rules
- [x] Unit Tests الأساسية

## Phase 2 — تشغيل جهازين (Multi-PC Sync) ✅

### 2.1 Connection Settings ✅
- [x] تحسين Connection Settings Screen
- [x] Test Connection مع Ping
- [x] Server Setup Checklist

### 2.2 Server Setup ✅
- [x] TCP/IP Configuration Guide
- [x] Firewall Port 1433
- [x] SQL Authentication Support

### 2.3 Concurrency Handling ✅
- [x] ConcurrencyService
- [x] DbUpdateConcurrencyException handling
- [x] Refresh Entity functionality

### 2.4 Refresh Strategy ✅
- [x] RefreshService
- [x] Auto-refresh support
- [x] Manual refresh support

## Phase 3 — تقارير الأقساط + طباعة 🔄
- [ ] شاشة تقرير الأقساط المستحقة
- [ ] Filter (تاريخ، حالة)
- [ ] طباعة FlowDocument

## Phase 4 — واتساب 🔄
- [ ] Phone Normalization Service ✅
- [ ] WhatsApp Link Generator
- [ ] Message Templates
- [ ] UI Integration

## Phase 5 — التحصيل اليومي 🔄
- [ ] Daily Cash View
- [ ] Cash Sources Definition
- [ ] Print Daily Report

## Phase 6 — Activity Log 🔄
- [x] EntityType, EntityId, BranchId ✅
- [ ] Activity Log View
- [ ] Filtering & Export

## Phase 7 — التدريب/كورسات 🔄
- [ ] Course Type (Course/Training)
- [ ] Training Management

## Phase 8 — الجودة والتسليم 🔄
- [ ] End-to-end Testing
- [ ] Multi-PC Testing
- [ ] Documentation


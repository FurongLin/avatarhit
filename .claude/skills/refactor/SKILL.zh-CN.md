# Refactor（重构）— 中文版

> 本文件是 `SKILL.md` 的中文对照版，仅供阅读参考。Claude Code 实际加载的是同目录下的 `SKILL.md`；修改技能行为请改英文原文，并同步更新本文件。
>
> 原描述（description）：在不改变行为的前提下进行精准的代码重构，以提升可维护性。涵盖提取函数、重命名变量、拆分“上帝函数”、增强类型安全、消除代码坏味道以及应用设计模式。比 repo-rebuilder 温和，适合渐进式改进。

## 概述

在不改变外部行为的前提下改进代码结构和可读性。重构是渐进的演化，而不是推倒重来。用于改进现有代码，而不是从零重写。

## 何时使用

以下情况使用本技能：

- 代码难以理解或维护
- 函数 / 类过大
- 需要处理代码坏味道（code smell）
- 由于代码结构问题，添加新功能很困难
- 用户提出“清理一下这段代码”“重构这个”“改进一下这个”

---

## 重构原则

### 黄金法则

1. **保持行为不变** —— 重构只改变代码“怎么做”，不改变“做什么”
2. **小步前进** —— 每次只做很小的改动，每改一步就测试
3. **善用版本控制** —— 在每个安全状态前后都提交
4. **测试必不可少** —— 没有测试，你不是在重构，只是在改代码
5. **一次只做一件事** —— 不要把重构和功能改动混在一起

### 何时不该重构

```
- 能正常运行且以后不会再改的代码（没坏就别修）
- 没有测试的关键生产代码（先补测试）
- 时间非常紧迫的时候
- “只是想改改”——必须有明确目的
```

---

## 常见代码坏味道及修复方法

### 1. 过长的方法 / 函数

```diff
# 不好：一个 200 行的函数包揽一切
- async function processOrder(orderId) {
-   // 50 行：获取订单
-   // 30 行：校验订单
-   // 40 行：计算价格
-   // 30 行：更新库存
-   // 20 行：创建发货单
-   // 30 行：发送通知
- }

# 好：拆分成职责单一的函数
+ async function processOrder(orderId) {
+   const order = await fetchOrder(orderId);
+   validateOrder(order);
+   const pricing = calculatePricing(order);
+   await updateInventory(order);
+   const shipment = await createShipment(order);
+   await sendNotifications(order, pricing, shipment);
+   return { order, pricing, shipment };
+ }
```

### 2. 重复代码

```diff
# 不好：同样的逻辑出现在多处
- function calculateUserDiscount(user) {
-   if (user.membership === 'gold') return user.total * 0.2;
-   if (user.membership === 'silver') return user.total * 0.1;
-   return 0;
- }
-
- function calculateOrderDiscount(order) {
-   if (order.user.membership === 'gold') return order.total * 0.2;
-   if (order.user.membership === 'silver') return order.total * 0.1;
-   return 0;
- }

# 好：提取公共逻辑
+ function getMembershipDiscountRate(membership) {
+   const rates = { gold: 0.2, silver: 0.1 };
+   return rates[membership] || 0;
+ }
+
+ function calculateUserDiscount(user) {
+   return user.total * getMembershipDiscountRate(user.membership);
+ }
+
+ function calculateOrderDiscount(order) {
+   return order.total * getMembershipDiscountRate(order.user.membership);
+ }
```

### 3. 过大的类 / 模块

```diff
# 不好：什么都管的“上帝对象”
- class UserManager {
-   createUser() { /* ... */ }
-   updateUser() { /* ... */ }
-   deleteUser() { /* ... */ }
-   sendEmail() { /* ... */ }
-   generateReport() { /* ... */ }
-   handlePayment() { /* ... */ }
-   validateAddress() { /* ... */ }
-   // 另外还有 50 个方法……
- }

# 好：每个类只承担单一职责
+ class UserService {
+   create(data) { /* ... */ }
+   update(id, data) { /* ... */ }
+   delete(id) { /* ... */ }
+ }
+
+ class EmailService {
+   send(to, subject, body) { /* ... */ }
+ }
+
+ class ReportService {
+   generate(type, params) { /* ... */ }
+ }
+
+ class PaymentService {
+   process(amount, method) { /* ... */ }
+ }
```

### 4. 过长的参数列表

```diff
# 不好：参数太多
- function createUser(email, password, name, age, address, city, country, phone) {
-   /* ... */
- }

# 好：把相关参数组合起来
+ interface UserData {
+   email: string;
+   password: string;
+   name: string;
+   age?: number;
+   address?: Address;
+   phone?: string;
+ }
+
+ function createUser(data: UserData) {
+   /* ... */
+ }

# 更好：复杂构造使用建造者模式
+ const user = UserBuilder
+   .email('test@example.com')
+   .password('secure123')
+   .name('Test User')
+   .address(address)
+   .build();
```

### 5. 依恋情结（Feature Envy）

```diff
# 不好：方法使用别的对象的数据多于自己的数据
- class Order {
-   calculateDiscount(user) {
-     if (user.membershipLevel === 'gold') {
+       return this.total * 0.2;
+     }
+     if (user.accountAge > 365) {
+       return this.total * 0.1;
+     }
+     return 0;
+   }
+ }

# 好：把逻辑移到拥有这些数据的对象中
+ class User {
+   getDiscountRate(orderTotal) {
+     if (this.membershipLevel === 'gold') return 0.2;
+     if (this.accountAge > 365) return 0.1;
+     return 0;
+   }
+ }
+
+ class Order {
+   calculateDiscount(user) {
+     return this.total * user.getDiscountRate(this.total);
+   }
+ }
```

### 6. 基本类型偏执（Primitive Obsession）

```diff
# 不好：用基本类型表示领域概念
- function sendEmail(to, subject, body) { /* ... */ }
- sendEmail('user@example.com', 'Hello', '...');

- function createPhone(country, number) {
-   return `${country}-${number}`;
- }

# 好：使用领域类型
+ class Email {
+   private constructor(public readonly value: string) {
+     if (!Email.isValid(value)) throw new Error('Invalid email');
+   }
+   static create(value: string) { return new Email(value); }
+   static isValid(email: string) { return /^[^\s@]+@[^\s@]+\.[^\s@]+$/.test(email); }
+ }
+
+ class PhoneNumber {
+   constructor(
+     public readonly country: string,
+     public readonly number: string
+   ) {
+     if (!PhoneNumber.isValid(country, number)) throw new Error('Invalid phone');
+   }
+   toString() { return `${this.country}-${this.number}`; }
+   static isValid(country: string, number: string) { /* ... */ }
+ }
+
+ // 用法
+ const email = Email.create('user@example.com');
+ const phone = new PhoneNumber('1', '555-1234');
```

### 7. 魔法数字 / 魔法字符串

```diff
# 不好：含义不明的值
- if (user.status === 2) { /* ... */ }
- const discount = total * 0.15;
- setTimeout(callback, 86400000);

# 好：使用具名常量
+ const UserStatus = {
+   ACTIVE: 1,
+   INACTIVE: 2,
+   SUSPENDED: 3
+ } as const;
+
+ const DISCOUNT_RATES = {
+   STANDARD: 0.1,
+   PREMIUM: 0.15,
+   VIP: 0.2
+ } as const;
+
+ const ONE_DAY_MS = 24 * 60 * 60 * 1000;
+
+ if (user.status === UserStatus.INACTIVE) { /* ... */ }
+ const discount = total * DISCOUNT_RATES.PREMIUM;
+ setTimeout(callback, ONE_DAY_MS);
```

### 8. 嵌套条件

```diff
# 不好：箭头形代码（层层缩进）
- function process(order) {
-   if (order) {
-     if (order.user) {
-       if (order.user.isActive) {
-         if (order.total > 0) {
-           return processOrder(order);
+         } else {
+           return { error: 'Invalid total' };
+         }
+       } else {
+         return { error: 'User inactive' };
+       }
+     } else {
+       return { error: 'No user' };
+     }
+   } else {
+     return { error: 'No order' };
+   }
+ }

# 好：卫语句 / 提前返回
+ function process(order) {
+   if (!order) return { error: 'No order' };
+   if (!order.user) return { error: 'No user' };
+   if (!order.user.isActive) return { error: 'User inactive' };
+   if (order.total <= 0) return { error: 'Invalid total' };
+   return processOrder(order);
+ }

# 更好：使用 Result 类型
+ function process(order): Result<ProcessedOrder, Error> {
+   return Result.combine([
+     validateOrderExists(order),
+     validateUserExists(order),
+     validateUserActive(order.user),
+     validateOrderTotal(order)
+   ]).flatMap(() => processOrder(order));
+ }
```

### 9. 死代码

```diff
# 不好：未使用的代码一直留着
- function oldImplementation() { /* ... */ }
- const DEPRECATED_VALUE = 5;
- import { unusedThing } from './somewhere';
- // 被注释掉的代码
- // function oldCode() { /* ... */ }

# 好：直接删除
+ // 删除未使用的函数、导入和被注释掉的代码
+ // 如果以后还需要，git 历史里都有
```

### 10. 狎昵关系（Inappropriate Intimacy）

```diff
# 不好：一个类深入访问另一个类的内部
- class OrderProcessor {
-   process(order) {
-     order.user.profile.address.street;  // 过度亲密
-     order.repository.connection.config;  // 破坏封装
+   }
+ }

# 好：让对象自己负责（Ask, don't tell）
+ class OrderProcessor {
+   process(order) {
+     order.getShippingAddress();  // Order 知道如何获取地址
+     order.save();  // Order 知道如何保存自己
+   }
+ }
```

---

## 提取方法（Extract Method）重构

### 重构前后对比

```diff
# 重构前：一个很长的函数
- function printReport(users) {
-   console.log('USER REPORT');
-   console.log('============');
-   console.log('');
-   console.log(`Total users: ${users.length}`);
-   console.log('');
-   console.log('ACTIVE USERS');
-   console.log('------------');
-   const active = users.filter(u => u.isActive);
-   active.forEach(u => {
-     console.log(`- ${u.name} (${u.email})`);
-   });
-   console.log('');
-   console.log(`Active: ${active.length}`);
-   console.log('');
-   console.log('INACTIVE USERS');
-   console.log('--------------');
-   const inactive = users.filter(u => !u.isActive);
-   inactive.forEach(u => {
-     console.log(`- ${u.name} (${u.email})`);
-   });
-   console.log('');
-   console.log(`Inactive: ${inactive.length}`);
- }

# 重构后：提取出的方法
+ function printReport(users) {
+   printHeader('USER REPORT');
+   console.log(`Total users: ${users.length}\n`);
+   printUserSection('ACTIVE USERS', users.filter(u => u.isActive));
+   printUserSection('INACTIVE USERS', users.filter(u => !u.isActive));
+ }
+
+ function printHeader(title) {
+   const line = '='.repeat(title.length);
+   console.log(title);
+   console.log(line);
+   console.log('');
+ }
+
+ function printUserSection(title, users) {
+   console.log(title);
+   console.log('-'.repeat(title.length));
+   users.forEach(u => console.log(`- ${u.name} (${u.email})`));
+   console.log('');
+   console.log(`${title.split(' ')[0]}: ${users.length}`);
+   console.log('');
+ }
```

---

## 引入类型安全

### 从无类型到有类型

```diff
# 重构前：没有类型
- function calculateDiscount(user, total, membership, date) {
-   if (membership === 'gold' && date.getDay() === 5) {
-     return total * 0.25;
-   }
-   if (membership === 'gold') return total * 0.2;
-   return total * 0.1;
- }

# 重构后：完整的类型安全
+ type Membership = 'bronze' | 'silver' | 'gold';
+
+ interface User {
+   id: string;
+   name: string;
+   membership: Membership;
+ }
+
+ interface DiscountResult {
+   original: number;
+   discount: number;
+   final: number;
+   rate: number;
+ }
+
+ function calculateDiscount(
+   user: User,
+   total: number,
+   date: Date = new Date()
+ ): DiscountResult {
+   if (total < 0) throw new Error('Total cannot be negative');
+
+   let rate = 0.1; // 默认 bronze
+
+   if (user.membership === 'gold' && date.getDay() === 5) {
+     rate = 0.25; // gold 会员周五额外优惠
+   } else if (user.membership === 'gold') {
+     rate = 0.2;
+   } else if (user.membership === 'silver') {
+     rate = 0.15;
+   }
+
+   const discount = total * rate;
+
+   return {
+     original: total,
+     discount,
+     final: total - discount,
+     rate
+   };
+ }
```

---

## 用于重构的设计模式

### 策略模式（Strategy Pattern）

```diff
# 重构前：条件分支逻辑
- function calculateShipping(order, method) {
-   if (method === 'standard') {
-     return order.total > 50 ? 0 : 5.99;
-   } else if (method === 'express') {
-     return order.total > 100 ? 9.99 : 14.99;
+   } else if (method === 'overnight') {
+     return 29.99;
+   }
+ }

# 重构后：策略模式
+ interface ShippingStrategy {
+   calculate(order: Order): number;
+ }
+
+ class StandardShipping implements ShippingStrategy {
+   calculate(order: Order) {
+     return order.total > 50 ? 0 : 5.99;
+   }
+ }
+
+ class ExpressShipping implements ShippingStrategy {
+   calculate(order: Order) {
+     return order.total > 100 ? 9.99 : 14.99;
+   }
+ }
+
+ class OvernightShipping implements ShippingStrategy {
+   calculate(order: Order) {
+     return 29.99;
+   }
+ }
+
+ function calculateShipping(order: Order, strategy: ShippingStrategy) {
+   return strategy.calculate(order);
+ }
```

### 责任链模式（Chain of Responsibility）

```diff
# 重构前：嵌套的校验逻辑
- function validate(user) {
-   const errors = [];
-   if (!user.email) errors.push('Email required');
+   else if (!isValidEmail(user.email)) errors.push('Invalid email');
+   if (!user.name) errors.push('Name required');
+   if (user.age < 18) errors.push('Must be 18+');
+   if (user.country === 'blocked') errors.push('Country not supported');
+   return errors;
+ }

# 重构后：责任链
+ abstract class Validator {
+   abstract validate(user: User): string | null;
+   setNext(validator: Validator): Validator {
+     this.next = validator;
+     return validator;
+   }
+   validate(user: User): string | null {
+     const error = this.doValidate(user);
+     if (error) return error;
+     return this.next?.validate(user) ?? null;
+   }
+ }
+
+ class EmailRequiredValidator extends Validator {
+   doValidate(user: User) {
+     return !user.email ? 'Email required' : null;
+   }
+ }
+
+ class EmailFormatValidator extends Validator {
+   doValidate(user: User) {
+     return user.email && !isValidEmail(user.email) ? 'Invalid email' : null;
+   }
+ }
+
+ // 构建责任链
+ const validator = new EmailRequiredValidator()
+   .setNext(new EmailFormatValidator())
+   .setNext(new NameRequiredValidator())
+   .setNext(new AgeValidator())
+   .setNext(new CountryValidator());
```

---

## 重构步骤

### 安全重构流程

```
1. 准备（PREPARE）
   - 确保已有测试（没有就先写）
   - 提交当前状态
   - 创建功能分支

2. 识别（IDENTIFY）
   - 找出要处理的代码坏味道
   - 理解代码在做什么
   - 规划重构方案

3. 重构（REFACTOR，小步进行）
   - 做一个小改动
   - 运行测试
   - 测试通过就提交
   - 重复

4. 验证（VERIFY）
   - 所有测试通过
   - 必要时进行手动测试
   - 性能不变或有所提升

5. 收尾（CLEAN UP）
   - 更新注释
   - 更新文档
   - 最终提交
```

---

## 重构检查清单

### 代码质量

- [ ] 函数短小（< 50 行）
- [ ] 每个函数只做一件事
- [ ] 没有重复代码
- [ ] 命名具有描述性（变量、函数、类）
- [ ] 没有魔法数字 / 魔法字符串
- [ ] 已删除死代码

### 结构

- [ ] 相关代码放在一起
- [ ] 模块边界清晰
- [ ] 依赖单向流动
- [ ] 没有循环依赖

### 类型安全

- [ ] 所有公开 API 都定义了类型
- [ ] 没有无正当理由的 `any` 类型
- [ ] 可空类型已显式标注

### 测试

- [ ] 重构后的代码有测试
- [ ] 测试覆盖边界情况
- [ ] 所有测试通过

---

## 常用重构操作

| 操作                                                   | 说明                                |
| ------------------------------------------------------ | ----------------------------------- |
| 提取方法（Extract Method）                             | 把一段代码变成一个方法              |
| 提取类（Extract Class）                                | 把部分行为移到新类中                |
| 提取接口（Extract Interface）                          | 从实现中抽出接口                    |
| 内联方法（Inline Method）                              | 把方法体移回调用处                  |
| 内联类（Inline Class）                                 | 把类的行为移回调用方                |
| 方法上移（Pull Up Method）                             | 把方法移到父类                      |
| 方法下移（Push Down Method）                           | 把方法移到子类                      |
| 重命名方法 / 变量（Rename Method/Variable）            | 提升清晰度                          |
| 引入参数对象（Introduce Parameter Object）             | 把相关参数组合在一起                |
| 以多态取代条件（Replace Conditional with Polymorphism）| 用多态代替 switch / if              |
| 以常量取代魔法数字（Replace Magic Number with Constant）| 使用具名常量                       |
| 分解条件（Decompose Conditional）                      | 拆分复杂条件                        |
| 合并条件（Consolidate Conditional）                    | 合并重复的条件                      |
| 以卫语句取代嵌套条件（Replace Nested Conditional with Guard Clauses） | 提前返回              |
| 引入空对象（Introduce Null Object）                    | 消除空值检查                        |
| 以类 / 枚举取代类型码（Replace Type Code with Class/Enum） | 强类型                          |
| 以委托取代继承（Replace Inheritance with Delegation）  | 组合优于继承                        |

// 登录页账号记忆：仅保存用户名，密码交由浏览器密码管理器处理
window.hydraulicLoginPrefs = {
    key: 'hydraulic.login.accounts',
    max: 8,

    get() {
        try {
            const raw = localStorage.getItem(this.key);
            const list = raw ? JSON.parse(raw) : [];
            return Array.isArray(list) ? list.filter(x => typeof x === 'string' && x) : [];
        } catch {
            return [];
        }
    },

    add(userName) {
        const name = (userName || '').trim();
        if (!name) return this.get();
        const list = this.get().filter(x => x.toLowerCase() !== name.toLowerCase());
        list.unshift(name);
        const kept = list.slice(0, this.max);
        try { localStorage.setItem(this.key, JSON.stringify(kept)); } catch { /* 隐私模式等场景忽略 */ }
        return kept;
    },

    clear() {
        try { localStorage.removeItem(this.key); } catch { /* 忽略 */ }
        return [];
    }
};

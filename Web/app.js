// Sleep Guard Dashboard JavaScript

const API_BASE = '/SleepGuard';
const DEVELOPER = 'j.griffiths92';
const VERSION = '0.1.0';
let statusRefreshInterval;

// Initialize on page load
document.addEventListener('DOMContentLoaded', () => {
    loadStatus();
    loadActivityLog();
    
    // Refresh status every 5 seconds
    statusRefreshInterval = setInterval(loadStatus, 5000);
    
    // Refresh activity log every 10 seconds
    setInterval(loadActivityLog, 10000);
});

/**
 * Load current plugin status
 */
async function loadStatus() {
    try {
        const response = await fetch(`${API_BASE}/status`);
        if (!response.ok) throw new Error('Failed to load status');
        
        const status = await response.json();
        
        // Update status cards
        document.getElementById('pluginStatus').textContent = status.enabled ? '✓ Active' : '✗ Inactive';
        document.getElementById('pluginStatus').className = `value ${status.enabled ? 'active' : 'inactive'}`;
        
        document.getElementById('preventionStatus').textContent = status.preventSleepDuringPlayback ? '✓ Enabled' : '✗ Disabled';
        document.getElementById('preventionStatus').className = `value ${status.preventSleepDuringPlayback ? 'active' : 'inactive'}`;
        
        document.getElementById('platform').textContent = status.platform;
        document.getElementById('version').textContent = `v${status.pluginVersion}`;
        
        document.getElementById('enableToggle').checked = status.enabled;
        document.getElementById('preventionToggle').checked = status.preventSleepDuringPlayback;
        document.getElementById('remoteStreamsToggle').checked = status.preventSleepForRemoteStreams;
        document.getElementById('localStreamsToggle').checked = status.preventSleepForLocalStreams;
        document.getElementById('notificationsToggle').checked = status.enableNotifications;
        document.getElementById('idleTime').value = status.idleTimeBeforeSleep;
        document.getElementById('minPlayback').value = status.minimumPlaybackDuration;
        
    } catch (error) {
        console.error('Error loading status:', error);
        updateStatusError();
    }
}

/**
 * Load activity log
 */
async function loadActivityLog() {
    try {
        const response = await fetch(`${API_BASE}/activity-log?limit=20`);
        if (!response.ok) throw new Error('Failed to load activity log');
        
        const data = await response.json();
        const activityLog = document.getElementById('activityLog');
        
        if (!data.activities || data.activities.length === 0) {
            activityLog.innerHTML = '<p class="loading">No recent activity</p>';
            return;
        }
        
        // Clear existing entries
        activityLog.innerHTML = '';
        
        // Add activity entries in reverse chronological order
        data.activities.reverse().forEach(activity => {
            const entry = document.createElement('div');
            entry.className = `activity-entry ${activity.type.toLowerCase()}`;
            
            const timestamp = formatTime(activity.timestamp);
            const icon = getActivityIcon(activity.type);
            
            entry.innerHTML = `
                <span class="activity-timestamp">${timestamp}</span>
                <span class="activity-message">${icon} ${activity.message}</span>
            `;
            
            activityLog.appendChild(entry);
        });
        
    } catch (error) {
        console.error('Error loading activity log:', error);
        document.getElementById('activityLog').innerHTML = '<p class="loading">Failed to load activity log</p>';
    }
}

/**
 * Toggle plugin enabled state
 */
async function toggleEnabled() {
    const toggle = document.getElementById('enableToggle');
    try {
        const response = await fetch(`${API_BASE}/configure`, {
            method: 'POST',
            headers: {
                'Content-Type': 'application/json'
            },
            body: JSON.stringify({
                enabled: toggle.checked,
                preventSleepDuringPlayback: null
            })
        });
        
        if (!response.ok) throw new Error('Failed to update configuration');
        
        loadStatus();
        loadActivityLog();
    } catch (error) {
        console.error('Error toggling plugin:', error);
        toggle.checked = !toggle.checked; // Revert on error
        alert('Failed to update configuration');
    }
}

/**
 * Toggle sleep prevention
 */
async function togglePrevention() {
    const toggle = document.getElementById('preventionToggle');
    try {
        const response = await fetch(`${API_BASE}/configure`, {
            method: 'POST',
            headers: {
                'Content-Type': 'application/json'
            },
            body: JSON.stringify({
                enabled: null,
                preventSleepDuringPlayback: toggle.checked
            })
        });
        
        if (!response.ok) throw new Error('Failed to update configuration');
        
        loadStatus();
        loadActivityLog();
    } catch (error) {
        console.error('Error toggling prevention:', error);
        toggle.checked = !toggle.checked; // Revert on error
        alert('Failed to update configuration');
    }
}

/**
 * Toggle remote streams prevention
 */
async function toggleRemoteStreams() {
    const toggle = document.getElementById('remoteStreamsToggle');
    try {
        const response = await fetch(`${API_BASE}/configure`, {
            method: 'POST',
            headers: { 'Content-Type': 'application/json' },
            body: JSON.stringify({ preventSleepForRemoteStreams: toggle.checked })
        });
        if (!response.ok) throw new Error('Failed to update');
        loadStatus();
    } catch (error) {
        console.error('Error:', error);
        toggle.checked = !toggle.checked;
        alert('Failed to update configuration');
    }
}

/**
 * Toggle local streams prevention
 */
async function toggleLocalStreams() {
    const toggle = document.getElementById('localStreamsToggle');
    try {
        const response = await fetch(`${API_BASE}/configure`, {
            method: 'POST',
            headers: { 'Content-Type': 'application/json' },
            body: JSON.stringify({ preventSleepForLocalStreams: toggle.checked })
        });
        if (!response.ok) throw new Error('Failed to update');
        loadStatus();
    } catch (error) {
        console.error('Error:', error);
        toggle.checked = !toggle.checked;
        alert('Failed to update configuration');
    }
}

/**
 * Toggle notifications
 */
async function toggleNotifications() {
    const toggle = document.getElementById('notificationsToggle');
    try {
        const response = await fetch(`${API_BASE}/configure`, {
            method: 'POST',
            headers: { 'Content-Type': 'application/json' },
            body: JSON.stringify({ enableNotifications: toggle.checked })
        });
        if (!response.ok) throw new Error('Failed to update');
        loadStatus();
    } catch (error) {
        console.error('Error:', error);
        toggle.checked = !toggle.checked;
        alert('Failed to update configuration');
    }
}

/**
 * Update idle time setting
 */
async function updateIdleTime() {
    const input = document.getElementById('idleTime');
    const value = parseInt(input.value) || 0;
    try {
        const response = await fetch(`${API_BASE}/configure`, {
            method: 'POST',
            headers: { 'Content-Type': 'application/json' },
            body: JSON.stringify({ idleTimeBeforeSleep: value })
        });
        if (!response.ok) throw new Error('Failed to update');
        loadStatus();
    } catch (error) {
        console.error('Error:', error);
        alert('Failed to update idle time');
    }
}

/**
 * Update minimum playback duration setting
 */
async function updateMinPlayback() {
    const input = document.getElementById('minPlayback');
    const value = parseInt(input.value) || 0;
    try {
        const response = await fetch(`${API_BASE}/configure`, {
            method: 'POST',
            headers: { 'Content-Type': 'application/json' },
            body: JSON.stringify({ minimumPlaybackDuration: value })
        });
        if (!response.ok) throw new Error('Failed to update');
        loadStatus();
    } catch (error) {
        console.error('Error:', error);
        alert('Failed to update playback duration');
    }
}

/**
 * Update status display on error
 */
function updateStatusError() {
    document.getElementById('pluginStatus').textContent = '✗ Error';
    document.getElementById('pluginStatus').className = 'value inactive';
    document.getElementById('preventionStatus').textContent = '✗ Error';
    document.getElementById('preventionStatus').className = 'value inactive';
}

/**
 * Format timestamp for display
 */
function formatTime(timestamp) {
    const date = new Date(timestamp);
    const hours = String(date.getHours()).padStart(2, '0');
    const minutes = String(date.getMinutes()).padStart(2, '0');
    const seconds = String(date.getSeconds()).padStart(2, '0');
    return `${hours}:${minutes}:${seconds}`;
}

/**
 * Get icon for activity type
 */
function getActivityIcon(type) {
    switch (type.toLowerCase()) {
        case 'info':
            return 'ℹ️';
        case 'warning':
            return '⚠️';
        case 'error':
            return '❌';
        default:
            return '•';
    }
}

/**
 * Format date for display
 */
function formatDate(timestamp) {
    const date = new Date(timestamp);
    const today = new Date();
    
    if (date.toDateString() === today.toDateString()) {
        return `Today ${formatTime(timestamp)}`;
    }
    
    const yesterday = new Date(today);
    yesterday.setDate(yesterday.getDate() - 1);
    
    if (date.toDateString() === yesterday.toDateString()) {
        return `Yesterday ${formatTime(timestamp)}`;
    }
    
    return date.toLocaleString();
}

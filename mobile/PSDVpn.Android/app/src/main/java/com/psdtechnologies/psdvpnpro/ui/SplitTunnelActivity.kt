package com.psdtechnologies.psdvpnpro.ui

import android.content.pm.ApplicationInfo
import android.content.pm.PackageManager
import android.graphics.drawable.Drawable
import android.os.Bundle
import android.view.LayoutInflater
import android.view.ViewGroup
import androidx.appcompat.app.AppCompatActivity
import androidx.core.widget.doAfterTextChanged
import androidx.lifecycle.lifecycleScope
import androidx.recyclerview.widget.LinearLayoutManager
import androidx.recyclerview.widget.RecyclerView
import com.psdtechnologies.psdvpnpro.data.VpnPreferences
import com.psdtechnologies.psdvpnpro.databinding.ActivitySplitTunnelBinding
import com.psdtechnologies.psdvpnpro.databinding.ItemAppSplitBinding
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

class SplitTunnelActivity : AppCompatActivity() {

    private lateinit var binding: ActivitySplitTunnelBinding
    private lateinit var prefs: VpnPreferences
    private var allApps: List<AppEntry> = emptyList()
    private lateinit var adapter: SplitAppAdapter

    data class AppEntry(
        val label: String,
        val packageName: String,
        val icon: Drawable?,
        var isBypassed: Boolean
    )

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        binding = ActivitySplitTunnelBinding.inflate(layoutInflater)
        setContentView(binding.root)

        prefs = VpnPreferences(this)

        binding.toolbarSplit.setNavigationIcon(androidx.appcompat.R.drawable.abc_ic_ab_back_material)
        binding.toolbarSplit.setNavigationOnClickListener { finish() }

        adapter = SplitAppAdapter { entry, checked ->
            entry.isBypassed = checked
            val current = prefs.getDisallowedPackages().toMutableSet()
            if (checked) {
                current.add(entry.packageName)
            } else {
                current.remove(entry.packageName)
            }
            prefs.setDisallowedPackages(current)
        }

        binding.rvApps.layoutManager = LinearLayoutManager(this)
        binding.rvApps.adapter = adapter

        binding.etSearchApps.doAfterTextChanged { text ->
            val q = text?.toString()?.trim()?.lowercase().orEmpty()
            val filtered = if (q.isEmpty()) {
                allApps
            } else {
                allApps.filter {
                    it.label.lowercase().contains(q) || it.packageName.lowercase().contains(q)
                }
            }
            adapter.submitList(filtered)
        }

        loadInstalledApps()
    }

    private fun loadInstalledApps() {
        lifecycleScope.launch {
            val loaded = withContext(Dispatchers.IO) {
                val pm = packageManager
                val bypassed = prefs.getDisallowedPackages()
                val installed = pm.getInstalledApplications(PackageManager.GET_META_DATA)
                installed.asSequence()
                    .filter { it.packageName != packageName }
                    .filter { (it.flags and ApplicationInfo.FLAG_SYSTEM) == 0 || pm.getLaunchIntentForPackage(it.packageName) != null }
                    .map { info ->
                        AppEntry(
                            label = pm.getApplicationLabel(info).toString(),
                            packageName = info.packageName,
                            icon = try {
                                pm.getApplicationIcon(info)
                            } catch (_: Exception) {
                                null
                            },
                            isBypassed = bypassed.contains(info.packageName)
                        )
                    }
                    .sortedWith(compareByDescending<AppEntry> { it.isBypassed }.thenBy { it.label.lowercase() })
                    .toList()
            }
            allApps = loaded
            adapter.submitList(loaded)
        }
    }

    private class SplitAppAdapter(
        private val onToggle: (AppEntry, Boolean) -> Unit
    ) : RecyclerView.Adapter<SplitAppAdapter.AppViewHolder>() {

        private var items: List<AppEntry> = emptyList()

        fun submitList(newItems: List<AppEntry>) {
            items = newItems
            notifyDataSetChanged()
        }

        override fun onCreateViewHolder(parent: ViewGroup, viewType: Int): AppViewHolder {
            val binding = ItemAppSplitBinding.inflate(
                LayoutInflater.from(parent.context),
                parent,
                false
            )
            return AppViewHolder(binding)
        }

        override fun onBindViewHolder(holder: AppViewHolder, position: Int) {
            holder.bind(items[position])
        }

        override fun getItemCount(): Int = items.size

        inner class AppViewHolder(
            private val binding: ItemAppSplitBinding
        ) : RecyclerView.ViewHolder(binding.root) {

            fun bind(entry: AppEntry) {
                binding.tvAppName.text = entry.label
                binding.tvPackageName.text = entry.packageName
                binding.ivAppIcon.setImageDrawable(entry.icon)

                binding.cbBypass.setOnCheckedChangeListener(null)
                binding.cbBypass.isChecked = entry.isBypassed
                binding.cbBypass.setOnCheckedChangeListener { _, isChecked ->
                    onToggle(entry, isChecked)
                }
                binding.root.setOnClickListener {
                    binding.cbBypass.toggle()
                }
            }
        }
    }
}
